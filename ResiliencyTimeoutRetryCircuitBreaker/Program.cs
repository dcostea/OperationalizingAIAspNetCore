using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using FakeChatClientTool;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Scalar.AspNetCore;
using Serilog;
using System.ClientModel;
using ResiliencyTimeoutRetryCircuitBreaker;
using ResiliencyMiddleware;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>()!;
  
  FakeChatClient client = new(options);

  Log.Information("[CHAT CLIENT: FakeChatClient]");

  return client;
});

// Pipeline order (outermost → innermost):
//   CircuitBreaker — decides whether execution is allowed at all; fails fast while OPEN
//   Retry          — retries transient faults with exponential back-off
//   Timeout        — bounds each individual attempt, so every retry is time-boxed
// Hybrid approach: MEAI chat-client middleware composition, Polly strategies inside.
// The breaker is ratio-based (Polly-native): it opens when FailureRatio of the calls
// within SamplingDuration failed, once at least MinimumThroughput calls were observed.
// ResiliencyOptions is only needed here, so it is read directly from configuration
// instead of being registered as its own DI singleton.
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  ResiliencyOptions options = configuration.GetSection("ResiliencyOptions")
    .Get<ResiliencyOptions>() ?? throw new InvalidOperationException("ResiliencyOptions section is missing.");
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  Microsoft.Extensions.Logging.ILogger circuitBreakerLogger = loggerFactory.CreateLogger("Resilience.CircuitBreaker");
  Microsoft.Extensions.Logging.ILogger retryLogger = loggerFactory.CreateLogger("Resilience.Retry");
  Microsoft.Extensions.Logging.ILogger timeoutLogger = loggerFactory.CreateLogger("Resilience.Timeout");

  return innerChatClient
    .AsBuilder()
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
  catch (BrokenCircuitException exception)
  {
    Log.Warning("[HTTP RESPONSE #{HttpRequestId}] [503 Service Unavailable] {Message}",
      httpRequestId, exception.Message);

    // The circuit is OPEN: too many attempts failed, so the breaker now fails fast
    // without even calling the provider.
    //
    // After BreakDuration expires, the circuit transitions to HALF-OPEN and allows one probe request.
    // If the probe succeeds (see "[CIRCUIT CLOSE]"), the circuit closes.
    // If the probe fails, the circuit re-opens immediately.
    return Results.Problem(
      title: "The local circuit breaker rejected the request without calling the AI provider.",
      detail: exception.Message,
      statusCode: StatusCodes.Status503ServiceUnavailable);
  }
  catch (TimeoutRejectedException exception)
  {
    Log.Error("[HTTP RESPONSE #{HttpRequestId}] [504 Gateway Timeout] Final provider attempt timed out after retries were exhausted — {Message}",
      httpRequestId, exception.Message);

    // The per-attempt timeout (Polly's TimeoutRejectedException) fired on the final attempt.
    // We surface it honestly as 504 Gateway Timeout.
    return Results.Problem(
      title: "Retries were exhausted and the final provider attempt timed out.",
      detail: exception.Message,
      statusCode: StatusCodes.Status504GatewayTimeout);
  }
  catch (ClientResultException exception)
  {
    int statusCode = exception.Status > 0
      ? exception.Status
      : StatusCodes.Status500InternalServerError;
    Log.Error(
      "[HTTP RESPONSE #{HttpRequestId}] [{StatusCode}] AI provider request failed — {Message}",
      httpRequestId,
      $"{statusCode} {ReasonPhrases.GetReasonPhrase(statusCode)}",
      exception.Message);

    return Results.Problem(
      title: "The AI provider returned an error.",
      detail: exception.Message,
      statusCode: statusCode);
  }
})
  .WithName("Chat")
  .WithDescription("Returns a response from the chat client. Resiliency strategies are configured.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json")
  .ProducesProblem(StatusCodes.Status500InternalServerError)
  .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
  .ProducesProblem(StatusCodes.Status504GatewayTimeout);

app.MapGet("/stats", (FakeChatClient fakeChatClient) =>
    Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithDescription("Returns statistics for the chat client.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

Log.Information("[SCENARIO: {Scenario}]", app.Services.GetRequiredService<FakeChatClient>().Scenario);

app.Run();
