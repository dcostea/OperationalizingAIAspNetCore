using System.ClientModel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using FakeChatClientTool;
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

// The earlier RateLimiting lesson acquired one permit per incoming HTTP request. This lesson
// uses the same fixed-window idea for provider-bound work, acquiring a variable number of
// permits from estimated chat-token cost. Exact hits bypass output setup, that budget, and
// the provider; semantic lookup is omitted so embedding spend does not obscure the result.
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  TokenBudgetOptions options = services.GetRequiredService<TokenBudgetOptions>();
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  return innerChatClient
    .AsBuilder()
      .UseExactPromptCache(
        options.CacheDuration,
        loggerFactory.CreateLogger("Cost.ExactPromptCache"))
      .UseOutputLimit(
        options.MaxOutputTokens,
        loggerFactory.CreateLogger("Cost.OutputLimit"))
      .UseTokenBudget(
        options.TokensPerWindow,
        options.Window,
        options.MaxOutputTokens,
        options.QueueLimit,
        loggerFactory.CreateLogger("Cost.TokenBudget"))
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
  HttpContext httpContext,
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
      title: "The request was rejected by the local chat-token budget - the provider was not called.",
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
  .WithSummary("Send a prompt through exact caching, output limiting, and local chat-token controls.");

app.MapGet("/stats", (FakeChatClient fakeChatClient) =>
    Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithSummary("Compare HTTP requests with provider calls to observe exact-cache bypass and local chat-token rejection.");

Log.Information("[SCENARIO: {Scenario}]", app.Services.GetRequiredService<FakeChatClient>().Scenario);

app.Run();
