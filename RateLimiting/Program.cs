using System.ClientModel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using ResiliencyMiddleware;
using FakeChatClientKit;
using RateLimiting;
using Scalar.AspNetCore;
using Serilog;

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

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  RateLimiterOptions options = configuration.GetSection("RateLimiterOptions")
    .Get<RateLimiterOptions>() ?? throw new InvalidOperationException("RateLimiterOptions section is missing.");
  return options;
});

// Pipeline (single strategy in this sample):
//   RateLimiter — shapes outbound calls to match the provider's own quota, rejecting
// locally BEFORE the provider is ever called once the local budget is spent.
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  RateLimiterOptions options = services.GetRequiredService<RateLimiterOptions>();
  Microsoft.Extensions.Logging.ILogger rateLimiterLogger = services.GetRequiredService<ILoggerFactory>()
    .CreateLogger("Resilience.RateLimiter");
  return innerChatClient
    .AsBuilder()
      .UseRateLimiter(
        options.PermitLimit,
        options.Window,
        options.QueueLimit,
        rateLimiterLogger)
    .Build();
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();
int httpRequestCount = 0;

app.MapPost("/chat", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  HttpContext httpContext,
  CancellationToken cancellationToken) =>
{
  int httpRequestId = Interlocked.Increment(ref httpRequestCount);
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST #{HttpRequestId}] Prompt: {Prompt}", httpRequestId, request.Message);

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync([new(ChatRole.User, request.Message)],
      cancellationToken: cancellationToken);
    Log.Information("[HTTP RESPONSE #{HttpRequestId}] [200 OK] [FINISH REASON: {FinishReason}] Chat response: {Answer}",
      httpRequestId, response.FinishReason?.ToString().ToLowerInvariant(), response.Text);

    return Results.Ok(new { answer = response.Text, finish_reason = response.FinishReason });
  }
  catch (RateLimitRejectedException exception)
  {
    Log.Warning(
      "[HTTP RESPONSE #{HttpRequestId}] [429 Too Many Requests] Rejected locally — {Message}",
      httpRequestId,
      exception.Message);

    int? retryAfterSeconds = null;
    if (exception.RetryAfter is TimeSpan retryAfter)
    {
      retryAfterSeconds = (int)Math.Ceiling(retryAfter.TotalSeconds);
      httpContext.Response.Headers.RetryAfter = retryAfterSeconds.Value.ToString();
    }

    return Results.Problem(
      title: "The request was rejected by the client-side rate limiter - the provider was not called.",
      detail: exception.Message,
      statusCode: StatusCodes.Status429TooManyRequests,
      extensions: new Dictionary<string, object?>
      {
        ["retryAfterSeconds"] = retryAfterSeconds
      });
  }
  catch (ClientResultException exception) when (exception.Status == StatusCodes.Status429TooManyRequests)
  {
    Log.Error(
      "[HTTP RESPONSE #{HttpRequestId}] [429 Too Many Requests] Rejected by provider — {Message}",
      httpRequestId,
      exception.Message);

    return Results.Problem(
      title: "The AI provider rejected the request - provider quota exhausted.",
      detail: exception.Message,
      statusCode: StatusCodes.Status429TooManyRequests);
  }
  catch (ClientResultException exception)
  {
    int statusCode = exception.Status > 0
      ? exception.Status
      : StatusCodes.Status500InternalServerError;
    Log.Error(
      "[HTTP RESPONSE #{HttpRequestId}] [{StatusCode}] Provider failed — {Message}",
      httpRequestId,
      $"{statusCode} {ReasonPhrases.GetReasonPhrase(statusCode)}",
      exception.Message);

    return Results.Problem(
      title: "The AI provider call failed.",
      detail: exception.Message,
      statusCode: statusCode);
  }
})
  .WithName("Chat")
  .WithSummary("Send a prompt to the rate-limit-protected IChatClient.");

app.MapGet("/stats", (FakeChatClient fakeChatClient) =>
    Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithSummary("Compare HTTP requests with provider calls to verify local rate limiting.");

Log.Information("[STARTUP] Primary provider scenario: {Scenario}", app.Services.GetRequiredService<FakeChatClient>().Scenario);

app.Run();
