using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using FakeChatClientKit;
using Scalar.AspNetCore;
using Serilog;
using HybridWebApiTimeoutRetryCircuitBreakerFallback;
using HybridChatClientMiddleware;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

// Primary provider — registered non-keyed so the /stats endpoint can receive it via DI.
// Configured with an intermittent-error scenario so the pipeline exercises all strategies.
builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClient")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClient section is missing.");
  FakeChatClient fakeChatClient = new(options);

  return fakeChatClient;
});

// Secondary provider — registered as a keyed service so it does not interfere with
// the non-keyed FakeChatClient used by the /stats endpoint.
// Configured with Scenario=None (always succeeds) and a distinct response template
// that makes it immediately clear the response came from the downgraded model.
builder.Services.AddKeyedSingleton("secondary", (serviceProvider, _) =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientSecondary")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClientSecondary section is missing.");

  return new FakeChatClient(options);
});

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  ResilientChatClientOptions options = configuration.GetSection("ResilientChatClient")
    .Get<ResilientChatClientOptions>() ?? throw new InvalidOperationException("ResilientChatClientOptions section is missing.");

  return options;
});

// Pipeline order (outermost → innermost):
//   Fallback       — graceful degradation cascade: cache → secondary model → static message
//   CircuitBreaker — decides whether execution is allowed at all; fails fast while OPEN
//   Retry          — retries transient faults with exponential back-off
//   Timeout        — bounds each individual attempt, so every retry is time-boxed
// Hybrid approach: MEAI chat-client middleware composition, Polly strategies inside.
// The fallback layer handles transient HttpRequestException, Polly's
// TimeoutRejectedException, and BrokenCircuitException — the caller always gets 200 OK.
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  FakeChatClient secondaryChatClient = services.GetRequiredKeyedService<FakeChatClient>("secondary");
  ResilientChatClientOptions options = services.GetRequiredService<ResilientChatClientOptions>();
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
  catch (Exception exception) when (exception is not OperationCanceledException)
  {
    // BrokenCircuitException, TimeoutRejectedException, and transient HttpRequestException
    // are all handled by the Fallback middleware and will NEVER reach this catch block.
    // Only non-transient errors (e.g. 400 Bad Request) or truly unexpected exceptions can arrive here.
    Log.Error("[UNHANDLED] Unexpected error escaped the resilience pipeline: {Message}", exception.Message);

    return Results.Problem(
      title: "Unexpected error.",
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

app.Run();
