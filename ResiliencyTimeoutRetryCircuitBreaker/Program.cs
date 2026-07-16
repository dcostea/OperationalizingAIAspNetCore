using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using FakeChatClientKit;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Scalar.AspNetCore;
using Serilog;
using ResiliencyMiddleware;
using System.ClientModel;
using ResiliencyTimeoutRetryCircuitBreaker;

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

    return Results.Ok(new { answer = response.Text, finish_reason = response.FinishReason });
  }
  catch (BrokenCircuitException exception)
  {
    Log.Error("[CIRCUIT OPEN] Chat request short-circuited - circuit is OPEN, provider was NOT called (failing fast): {Message}", exception.Message);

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
    Log.Error("[TIMEOUT] Chat request timed out after exhausting all retry attempts: {Message}", exception.Message);

    // The per-attempt timeout (Polly's TimeoutRejectedException) fired on the final attempt.
    // We surface it honestly as 504 Gateway Timeout.
    return Results.Problem(
      title: "The request timed out waiting for the AI provider after exhausting all retry attempts.",
      detail: exception.Message,
      statusCode: StatusCodes.Status504GatewayTimeout);
  }
  catch (ClientResultException exception)
  {
    Log.Error("[ERROR] {Message}", exception.Message);

    return Results.Problem(
      title: "The request failed due to a provider error.",
      detail: exception.Message,
      statusCode: exception.Status > 0 ? exception.Status : StatusCodes.Status500InternalServerError);
  }
})
  .WithName("Chat")
  .WithSummary("Send a prompt to the protected IChatClient.");

app.MapGet("/stats", (FakeChatClient fakeChatClient) =>
    Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithSummary("Read the fake provider's call statistics.");

Log.Information("[START] Fake provider scenario: {Scenario}", app.Services.GetRequiredService<FakeChatClient>().Scenario);

app.Run();
