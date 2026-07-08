using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using FakeChatClientKit;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Scalar.AspNetCore;
using Serilog;
using WebApiTimeoutRetryCircuitBreaker;
using System.ClientModel;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClient").Get<FakeChatClientOptions>() ?? new FakeChatClientOptions();
  FakeChatClient fakeChatClient = new(options);

  return fakeChatClient;
});

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  ResilientChatClientOptions resilientChatClientOptions = configuration.GetSection("ResilientChatClient").Get<ResilientChatClientOptions>() ?? new ResilientChatClientOptions();

  return resilientChatClientOptions;
});

builder.Services.AddChatClient(services =>
{
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  ResilientChatClientOptions resilientChatClientOptions = services.GetRequiredService<ResilientChatClientOptions>();
  ResilientChatClient resilientChatClient = new(innerChatClient, resilientChatClientOptions, loggerFactory);

  return resilientChatClient;
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  ILogger<Program> logger,
  CancellationToken cancellationToken) =>
{
  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(
      request.Message,
      cancellationToken: cancellationToken);
    logger.LogInformation("[OK] Chat request succeeded: {Answer}", response.Text);

    return Results.Ok(new { answer = response.Text });
  }
  catch (BrokenCircuitException exception)
  {
    logger.LogError("[CIRCUIT OPEN] Chat request short-circuited - circuit is OPEN, provider was NOT called (failing fast): {Message}", exception.Message);

    // The circuit is OPEN: too many attempts failed, so the breaker now fails fast
    // without even calling the provider.
    // 
    // After BreakDuration expires, the circuit transitions to HALF-OPEN and allows one probe request.
    // If the probe succeeds (see "[CIRCUIT STATE: CLOSED]"), the circuit closes.
    // If the probe fails, the circuit re-opens immediately.
    return Results.Problem(
      title: "The request was short-circuited - circuit is OPEN.",
      detail: exception.Message,
      statusCode: StatusCodes.Status503ServiceUnavailable);
  }
  catch (TimeoutRejectedException exception)
  {
    logger.LogError("[TIMEOUT] Chat request timed out after exhausting all retry attempts: {Message}", exception.Message);

    // The per-attempt timeout fired on the final attempt. We surface it honestly as 504 Gateway Timeout.
    return Results.Problem(
      title: "The request timed out waiting for the AI provider after exhausting all retry attempts.",
      detail: exception.Message,
      statusCode: StatusCodes.Status504GatewayTimeout);
  }
  catch (ClientResultException exception)
  {
    logger.LogError("[RETRIES EXHAUSTED] Chat request failed - all retries exhausted, provider was called but kept failing: {Message}", exception.Message);

    // A transient fault survived all retry attempts. The circuit may have opened
    // as a result of these failures — ResilientChatClient already logged the accurate state.
    return Results.Problem(
      title: "The request failed - all retries exhausted.",
      detail: exception.Message,
      statusCode: StatusCodes.Status502BadGateway);
  }
})
  .WithName("Chat")
  .WithTags("Chat")
  .WithSummary("Send a prompt to the protected IChatClient.")
  .WithDescription("The IChatClient is wrapped in a Polly resilience pipeline (timeout → retry → circuit breaker): a per-attempt timeout bounds slow calls (504), retry-with-backoff repeats on transient faults (502), and a circuit breaker fails fast when the provider stays unhealthy (503).");

app.MapGet("/stats", (FakeChatClient fakeChatClient) =>
    Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithSummary("Read the fake provider's call statistics.");

app.Run();
