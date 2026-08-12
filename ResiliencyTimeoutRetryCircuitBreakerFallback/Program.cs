using FakeChatClientTool;
using ResiliencyMiddleware;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using ResiliencyTimeoutRetryCircuitBreakerFallback;
using Scalar.AspNetCore;
using Serilog;
using System.ClientModel;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClientOptions section is missing.");
  FakeChatClient client = new(options);
  return client;
});

builder.Services.AddKeyedSingleton("secondary", (serviceProvider, _) =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptionsSecondary")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClientOptionsSecondary section is missing.");
  FakeChatClient secondaryClient = new(options);
  return secondaryClient;
});

// Pipeline order (outermost → innermost):
//   Fallback       — graceful degradation cascade: cache → secondary model → static message
//   CircuitBreaker — decides whether execution is allowed at all; fails fast while OPEN
//   Retry          — retries transient faults with exponential back-off
//   Timeout        — bounds each individual attempt, so every retry is time-boxed
// Hybrid approach: MEAI chat-client middleware composition, Polly strategies inside.
// The fallback layer handles transient ClientResultException, Polly's
// TimeoutRejectedException, and BrokenCircuitException as degraded 200 responses.
// ResiliencyOptions is only needed here, so it is read directly from configuration
// instead of being registered as its own DI singleton.
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  FakeChatClient secondaryChatClient = services.GetRequiredKeyedService<FakeChatClient>("secondary");
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  ResiliencyOptions options = configuration.GetSection("ResiliencyOptions")
    .Get<ResiliencyOptions>() ?? throw new InvalidOperationException("ResiliencyOptions section is missing.");
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  Microsoft.Extensions.Logging.ILogger fallbackLogger = loggerFactory.CreateLogger("Resilience.Fallback");
  Microsoft.Extensions.Logging.ILogger circuitBreakerLogger = loggerFactory.CreateLogger("Resilience.CircuitBreaker");
  Microsoft.Extensions.Logging.ILogger retryLogger = loggerFactory.CreateLogger("Resilience.Retry");
  Microsoft.Extensions.Logging.ILogger timeoutLogger = loggerFactory.CreateLogger("Resilience.Timeout");

  return innerChatClient
    .AsBuilder()
      .UseFallback(secondaryChatClient, options.DegradedMessage, fallbackLogger)
      .UseCircuitBreaker(options.FailureRatio, options.SamplingDuration, options.MinimumThroughput, options.BreakDuration, circuitBreakerLogger)
      .UseRetry(options.MaxRetryAttempts, options.RetryBaseDelay, retryLogger)
      .UseTimeout(options.AttemptTimeout, timeoutLogger)
    .Build();
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();
int httpRequestCount = 0;

app.MapPost("/chat", async (
  [FromBody] ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  int httpRequestId = Interlocked.Increment(ref httpRequestCount);
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST #{HttpRequestId}] {Prompt}", httpRequestId, request.Message);

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync([new(ChatRole.User, request.Message)],
      cancellationToken: cancellationToken);
    Log.Information("[HTTP RESPONSE #{HttpRequestId}] [200 OK] [FINISH REASON: {FinishReason}] {Answer}",
      httpRequestId, response.FinishReason?.ToString().ToLowerInvariant(), response.Text);

    return Results.Ok(new { answer = response.Text, finish_reason = response.FinishReason });
  }
  catch (ClientResultException exception)
  {
    int statusCode = exception.Status > 0
      ? exception.Status
      : StatusCodes.Status500InternalServerError;
    Log.Error(
      "[HTTP RESPONSE #{HttpRequestId}] [{StatusCode}] Failed — {Message}",
      httpRequestId,
      $"{statusCode} {ReasonPhrases.GetReasonPhrase(statusCode)}",
      exception.Message);

    return Results.Problem(
      title: "The AI provider returned an error response.",
      detail: exception.Message,
      statusCode: statusCode);
  }
  catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
  {
    throw;
  }
  catch (Exception exception)
  {
    Log.Error("[HTTP RESPONSE #{HttpRequestId}] [500 Internal Server Error] Unexpected failure — {Message}",
      httpRequestId, exception.Message);
    return Results.Problem(
      title: "The request failed due to an unexpected error.",
      detail: exception.Message,
      statusCode: StatusCodes.Status500InternalServerError);
  }
})
  .WithName("Chat")
  .WithSummary("Send a prompt to the protected IChatClient.");

app.MapGet("/stats", (
  FakeChatClient primary,
  [FromKeyedServices("secondary")] FakeChatClient secondary) =>
    Results.Ok(new
    {
      Primary = primary.GetStats(),
      Secondary = secondary.GetStats()
    }))
  .WithName("Stats")
  .WithSummary("Read call statistics for both providers.");

Log.Information("[PRIMARY SCENARIO: {Scenario}]", app.Services.GetRequiredService<FakeChatClient>().Scenario);
Log.Information("[SECONDARY SCENARIO: {Scenario}]", app.Services.GetRequiredKeyedService<FakeChatClient>("secondary").Scenario);

app.Run();
