using System.ClientModel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using FakeChatClientKit;
using Scalar.AspNetCore;
using Serilog;
using ResiliencyMiddleware;
using TokenBudgetControl;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClientOptions section is missing.");
  FakeChatClient fakeChatClient = new(options);

  return fakeChatClient;
});

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  TokenBudgetOptions options = configuration.GetSection("TokenBudgetOptions")
    .Get<TokenBudgetOptions>() ?? throw new InvalidOperationException("TokenBudgetOptions section is missing.");

  return options;
});

// Pipeline (single strategy in this sample):
//   TokenBudget — estimates the token cost of each call and rejects locally BEFORE the
// provider is ever called once the local per-window token budget is spent.
// Providers often meter tokens per minute, not just requests per minute,
// so a single large prompt can consume the same quota as many small ones.
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  TokenBudgetOptions options = services.GetRequiredService<TokenBudgetOptions>();
  Microsoft.Extensions.Logging.ILogger tokenBudgetLogger = services.GetRequiredService<ILoggerFactory>()
    .CreateLogger("Resilience.TokenBudget");
  return innerChatClient
    .AsBuilder()
      .UseTokenBudget(
        options.TokensPerWindow,
        options.Window,
        options.ReservedOutputTokens,
        options.QueueLimit,
        tokenBudgetLogger)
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
      title: "The request was rejected by the client-side token budget - the provider was not called.",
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
  .WithSummary("Send a prompt to the token-budget-protected IChatClient.");

app.MapGet("/stats", (FakeChatClient fakeChatClient) =>
    Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithSummary("Compare HTTP requests with provider calls to verify local token admission control.");

Log.Information("[STARTUP] Primary provider scenario: {Scenario}", app.Services.GetRequiredService<FakeChatClient>().Scenario);

app.Run();
