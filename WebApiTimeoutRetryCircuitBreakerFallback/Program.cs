using FakeChatClientKit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;
using WebApiRetryCircuitBreakerFallback;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));
builder.Services.AddOpenApi();

// Primary provider — registered non-keyed so the /stats endpoint can receive it via DI.
// Configured with an intermittent-error scenario so the pipeline exercises all strategies.
builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClient")
    .Get<FakeChatClientOptions>() ?? new FakeChatClientOptions();
  return new FakeChatClient(options);
});

// Secondary provider — registered as a keyed service so it does not interfere with
// the non-keyed FakeChatClient used by the /stats endpoint.
// Configured with Scenario=None (always succeeds) and a distinct response template
// that makes it immediately clear the response came from the downgraded model.
builder.Services.AddKeyedSingleton<FakeChatClient>("secondary", (serviceProvider, _) =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientSecondary")
    .Get<FakeChatClientOptions>() ?? new FakeChatClientOptions();
  return new FakeChatClient(options);
});

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  ResilientChatClientOptions options = configuration.GetSection("ResilientChatClient")
    .Get<ResilientChatClientOptions>() ?? new ResilientChatClientOptions();
  return options;
});

// https://www.perplexity.ai/search/a18461a1-90bc-4b3b-a646-a1e336042b70
/*
[Certain] Timeout: “Don’t wait forever; bound one execution.”
[Certain] Retry → Timeout: “Each retry attempt is individually time-boxed.”
[Certain] Circuit Breaker → Retry → Timeout: “First decide whether execution is allowed at all; if yes, retries happen; every attempt is still time-bound.”
[Certain] Fallback → Circuit Breaker → Retry → Timeout: “Try the full primary pipeline, then degrade gracefully when the primary path is unavailable or exhausted.” 
 */

builder.Services.AddSingleton<ResilienceMiddleware>();

builder.Services.AddChatClient(services =>
{
  ResilienceMiddleware middleware = services.GetRequiredService<ResilienceMiddleware>();

  // Pipeline order: first .Use() = outermost (intercepts first, last out).
  // Fallback → Circuit Breaker → Retry → Timeout → primary provider.
  return services.GetRequiredService<FakeChatClient>()
    .AsBuilder()
    .Use(middleware.Fallback, null)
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
  catch (Exception exception) when (exception is not OperationCanceledException)
  {
    // CircuitOpenException, TimeoutException, and transient HttpRequestException
    // are all handled by the Fallback middleware and will NEVER reach this catch block.
    // Only non-transient errors (e.g. 400 Bad Request) or truly unexpected exceptions can arrive here.
    logger.LogError("[UNHANDLED] Unexpected error escaped the resilience pipeline: {Message}", exception.Message);

    return Results.Problem(
      title: "Unexpected error.",
      detail: exception.Message,
      statusCode: StatusCodes.Status500InternalServerError);
  }
})
  .WithName("Chat")
  .WithTags("Chat")
  .WithSummary("Send a prompt to the protected IChatClient.")
  .WithDescription(
    "The IChatClient is wrapped in a delegate middleware resilience pipeline " +
    "(fallback → circuit breaker → retry → per-attempt timeout) implementing graceful degradation. " +
    "When the primary fails, the fallback mechanism steps down through degradation tiers: " +
    "Tier 1 — cached last-known-good response (same model, not real-time); " +
    "Tier 2 — secondary (downgraded) model (real-time, lower capability); " +
    "Tier 3 — static degraded message (minimal, but never a crash). " +
    "The caller always receives a response — never a raw error.");

app.MapGet("/stats", (
  FakeChatClient primary,
  [FromKeyedServices("secondary")] FakeChatClient secondary) =>
{
  FakeChatClientStats primaryStats = primary.GetStats();
  FakeChatClientStats secondaryStats = secondary.GetStats();

  return Results.Ok(new
  {
    Primary = new
    {
      primaryStats.TotalCalls,
      primaryStats.SuccessfulCalls,
      primaryStats.TransientServerErrorCalls,
      primaryStats.NonTransientErrorCalls,
      primaryStats.RequestRateLimitedCalls,
      primaryStats.TokenRateLimitedCalls,
      primaryStats.InFlight,
      primaryStats.MaxObservedConcurrency
    },
    Secondary = new
    {
      secondaryStats.TotalCalls,
      secondaryStats.SuccessfulCalls,
      secondaryStats.TransientServerErrorCalls,
      secondaryStats.InFlight
    }
  });
})
  .WithName("Stats")
  .WithTags("Diagnostics")
  .WithSummary("Read call statistics for both providers.")
  .WithDescription(
    "Compare primary vs secondary call counts to see how often the fallback pipeline " +
    "routed requests to the downgraded model.");

app.Run();
