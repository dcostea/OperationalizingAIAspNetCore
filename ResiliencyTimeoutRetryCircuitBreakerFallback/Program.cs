using FakeChatClientTool;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using ResiliencyTimeoutRetryCircuitBreakerFallback;
using Scalar.AspNetCore;
using Serilog;
using System.ClientModel;
using ResiliencyMiddleware;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

// Add a primary FakeChatClient singleton for the primary model,
// which will be used for the main chat requests.
builder.Services.AddKeyedSingleton("PRIMARY", (services, _) =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>()!;

  FakeChatClient primaryClient = new(options);

  Log.Information("[PRIMARY CHAT CLIENT: FakeChatClient]");

  return primaryClient;
});

// Add a secondary FakeChatClient singleton for the secondary model,
// which will be used as a fallback when the primary model fails.
builder.Services.AddKeyedSingleton("SECONDARY", (services, _) =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptionsSecondary")
    .Get<FakeChatClientOptions>()!;

  FakeChatClient secondaryClient = new(options);

  Log.Information("[SECONDARY CHAT CLIENT: FakeChatClient]");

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
builder.Services.AddKeyedChatClient("PRIMARY", services =>
{
  FakeChatClient primaryChatClient = services.GetRequiredKeyedService<FakeChatClient>("PRIMARY");
  FakeChatClient secondaryChatClient = services.GetRequiredKeyedService<FakeChatClient>("SECONDARY");
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  ResiliencyOptions options = configuration.GetSection("ResiliencyOptions")
    .Get<ResiliencyOptions>()!;
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  Microsoft.Extensions.Logging.ILogger fallbackLogger = loggerFactory.CreateLogger("Resilience.Fallback");
  Microsoft.Extensions.Logging.ILogger circuitBreakerLogger = loggerFactory.CreateLogger("Resilience.CircuitBreaker");
  Microsoft.Extensions.Logging.ILogger retryLogger = loggerFactory.CreateLogger("Resilience.Retry");
  Microsoft.Extensions.Logging.ILogger timeoutLogger = loggerFactory.CreateLogger("Resilience.Timeout");
  
  return primaryChatClient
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
  ChatDomain.ChatRequest request,
  [FromKeyedServices("PRIMARY")] IChatClient chatClient,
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
  .WithDescription("Returns a response from the primary chat client, with resiliency strategies configured.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json")
  .ProducesProblem(StatusCodes.Status500InternalServerError);

app.MapGet("/stats", (
  [FromKeyedServices("PRIMARY")] FakeChatClient primary,
  [FromKeyedServices("SECONDARY")] FakeChatClient secondary) =>
    Results.Ok(new
    {
      Primary = primary.GetStats(),
      Secondary = secondary.GetStats()
    }))
  .WithName("Stats")
  .WithDescription("Returns statistics for the primary and secondary chat clients.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

app.Run();
