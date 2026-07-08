using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using ChatClientMiddleware;
using FakeChatClientKit;
using Scalar.AspNetCore;
using Serilog;
using WebApiTimeoutRetry;
using System.ClientModel;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClient")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClient section is missing.");
  FakeChatClient fakeChatClient = new(options);

  return fakeChatClient;
});

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  ResilientChatClientOptions options = configuration.GetSection("ResilientChatClient")
    .Get<ResilientChatClientOptions>() ?? throw new InvalidOperationException("ResilientChatClientOptions section is missing.");

  return options;
});

// Pipeline order (outermost → innermost):
//   Retry   — retries transient faults with exponential back-off
//   Timeout — bounds each individual attempt, so every retry is time-boxed
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  ResilientChatClientOptions options = services.GetRequiredService<ResilientChatClientOptions>();
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  Microsoft.Extensions.Logging.ILogger retryLogger = loggerFactory.CreateLogger("Resilience.Retry");
  Microsoft.Extensions.Logging.ILogger timeoutLogger = loggerFactory.CreateLogger("Resilience.Timeout");

  return innerChatClient
    .AsBuilder()
      .UseRetry(options.MaxRetryAttempts, options.RetryBaseDelay, retryLogger)
      .UseTimeout(options.AttemptTimeout, timeoutLogger)
    .Build();
});


builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(request.Message,
      cancellationToken: cancellationToken);
    Log.Information("[OK] Chat request succeeded: {Answer}", response.Text);

    return Results.Ok(new { answer = response.Text });
  }
  catch (TimeoutException exception)
  {
    Log.Error("[TIMEOUT] Chat request timed out after exhausting all retry attempts: {Message}", exception.Message);

    // All retry attempts were exhausted and every attempt timed out.
    // The per-attempt timeout fired on the final attempt.
    return Results.Problem(
      title: "The request timed out waiting for the AI provider after exhausting all retry attempts.",
      detail: exception.Message,
      statusCode: StatusCodes.Status504GatewayTimeout);
  }
  catch (ClientResultException exception)
  {
    Log.Error("[RETRIES EXHAUSTED] Chat request failed - all retries exhausted, provider was called but kept failing: {Message}", exception.Message);

    // A transient fault survived all retry attempts.
    return Results.Problem(
      title: "The request failed - all retries exhausted.",
      detail: exception.Message,
      statusCode: StatusCodes.Status502BadGateway);
  }
})
  .WithName("Chat")
  .WithSummary("Send a prompt to the timeout-and-retry-protected IChatClient.");

app.MapGet("/stats", (FakeChatClient fakeChatClient) => 
    Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithSummary("Read the fake provider's call statistics.");

app.Run();
