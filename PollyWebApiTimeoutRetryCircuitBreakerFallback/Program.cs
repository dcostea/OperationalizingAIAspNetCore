using FakeChatClientKit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;
using WebApiTimeoutRetryCircuitBreakerFallback;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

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

builder.Services.AddChatClient(services =>
{
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  FakeChatClient primary = services.GetRequiredService<FakeChatClient>();
  FakeChatClient secondary = services.GetRequiredKeyedService<FakeChatClient>("secondary");
  ResilientChatClientOptions options = services.GetRequiredService<ResilientChatClientOptions>();
  return new ResilientChatClient(primary, secondary, options, loggerFactory);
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
  catch (Exception exception) when (exception is not OperationCanceledException)
  {
    // BrokenCircuitException, TimeoutRejectedException, and transient ClientResultException
    // are all handled by the Fallback strategy inside ResilientChatClient and will NEVER
    // reach this catch block. Only non-transient errors (e.g. 400 Bad Request) or truly
    // unexpected exceptions can arrive here.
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
    "The IChatClient is wrapped in a Polly resilience pipeline " +
    "(fallback → circuit breaker → retry → per-attempt timeout). " +
    "The fallback strategy degrades gracefully through a cache, then a secondary (downgraded) model, " +
    "then a static message, before any error is ever surfaced to the caller.");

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
