using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using FakeChatClientKit;
using Scalar.AspNetCore;
using Serilog;
using WebApiTimeoutRetry;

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
  // Retry → Timeout → inner provider.
  return innerChatClient
    .AsBuilder()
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
  catch (TimeoutException exception)
  {
    logger.LogError("[TIMEOUT] Chat request timed out after exhausting all retry attempts: {Message}", exception.Message);

    // All retry attempts were exhausted and every attempt timed out.
    // The per-attempt timeout fired on the final attempt.
    return Results.Problem(
      title: "The request timed out waiting for the AI provider after exhausting all retry attempts.",
      detail: exception.Message,
      statusCode: StatusCodes.Status504GatewayTimeout);
  }
  catch (HttpRequestException exception)
  {
    logger.LogError("[RETRIES EXHAUSTED] Chat request failed - all retries exhausted, provider was called but kept failing: {Message}", exception.Message);

    // A transient fault survived all retry attempts.
    return Results.Problem(
      title: "The request failed - all retries exhausted.",
      detail: exception.Message,
      statusCode: StatusCodes.Status502BadGateway);
  }
})
  .WithName("Chat")
  .WithTags("Chat")
  .WithSummary("Send a prompt to the timeout-and-retry-protected IChatClient.")
  .WithDescription("The IChatClient is wrapped in a delegate middleware resilience pipeline with two strategies (retry → timeout): a per-attempt timeout bounds slow calls (504), and retry-with-exponential-backoff repeats on transient faults (502). Compare /stats TotalCalls versus logical request count to see the retries in action.");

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
  .WithDescription("Shows how many physical calls the provider received versus how many succeeded or failed. The gap between logical requests and TotalCalls is the retries the pipeline performed.");

app.Run();
