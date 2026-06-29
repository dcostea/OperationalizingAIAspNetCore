using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using FakeChatClientKit;
using Scalar.AspNetCore;
using Serilog;
using WebApiCircuitBreaker;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));
builder.Services.AddOpenApi();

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

builder.Services.AddSingleton<ResilienceMiddleware>();

builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  ResilienceMiddleware middleware = services.GetRequiredService<ResilienceMiddleware>();

  // Pipeline order: first .Use() = outermost.
  // CircuitBreaker → Retry → Timeout → inner provider.
  return innerChatClient
    .AsBuilder()
    .Use(middleware.CircuitBreaker, null)
    .Use(middleware.Retry, null)
    .Use(middleware.Timeout, null)
    .Build();
});

WebApplication app = builder.Build();

if (app.Environment.IsDevelopment())
{
  app.MapOpenApi();
  app.MapScalarApiReference();
}

app.UseHttpsRedirection();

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
  catch (CircuitOpenException exception)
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
  catch (TimeoutException exception)
  {
    logger.LogError("[TIMEOUT] Chat request timed out - per-attempt timeout fired: {Message}", exception.Message);

    // We surface it honestly as 504 Gateway Timeout.
    return Results.Problem(
      title: "The request timed out - per-attempt timeout fired.",
      detail: exception.Message,
      statusCode: StatusCodes.Status504GatewayTimeout);
  }
  catch (HttpRequestException exception)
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
  .WithSummary("Send a prompt directly to the protected IChatClient.")
  .WithDescription("The IChatClient is wrapped in a delegate middleware resilience pipeline (circuit breaker → retry → per-attempt timeout): a per-attempt timeout bounds slow calls (504), retry-with-backoff repeats on transient faults (502), and a circuit breaker fails fast when the provider stays unhealthy (503).");

app.MapGet("/stats", (FakeChatClient provider) =>
{
  FakeChatClientStats stats = provider.GetStats();
  return Results.Ok(new
  {
    stats.TotalCalls,
    stats.SuccessfulCalls,
    stats.TransientServerErrorCalls,
    stats.NonTransientErrorCalls,
    stats.RequestRateLimitedCalls,
    stats.TokenRateLimitedCalls,
    stats.InFlight,
    stats.MaxObservedConcurrency
  });
})
  .WithName("Stats")
  .WithTags("Diagnostics")
  .WithSummary("Read the fake provider's call statistics.")
  .WithDescription("Shows how many physical calls the provider received versus how many succeeded or were rate-limited. The gap between logical requests and total calls is the retries the pipeline performed.");

app.Run();
