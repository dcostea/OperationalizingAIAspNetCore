using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using System.Threading.RateLimiting;

/*
Providers often enforce tokens per minute, not just requests per minute.
This sample estimates token usage before a call and rejects or queues work when the minute budget is exhausted. 
 
When to use
Your provider quota is dominated by tokens-per-minute rather than raw request count.

Prompt sizes vary a lot.

You want to block huge requests before they hit the upstream model.

Why it helps
A single giant prompt can consume the same quota as many small requests. Token-aware admission control is closer to how the provider actually meters you.

Suggested teaching sequence
If you want to teach the concept progressively:

Start with Sample 1 to show easy protection at the HTTP edge.

Add Sample 2 to explain why request count is not the same as concurrent load.

Finish with Sample 3 to show that provider quotas are often token-based, so request-count limiting is still incomplete.

Test the samples
Use a simple load tool to trigger the limits:

bash
# 20 concurrent requests for 30 seconds
bombardier -c 20 -d 30s -m POST -H 'Content-Type: application/json' \
  -b '{"prompt":"Explain throughput limits in one paragraph"}' \
  http://localhost:5000/ask
You should observe:

Sample 1: increasing 429 responses after the RPM limit is reached.
Sample 2: immediate 429 responses once all concurrency slots are occupied.
Sample 3: short prompts pass more often than large prompts because the limiter meters estimated token cost.
 */

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();

var configuration = new ConfigurationBuilder().AddUserSecrets<Program>().Build();
var model = configuration["OpenAI:ModelId"];
var apiKey = configuration["OpenAI:ApiKey"];

builder.Services.AddSingleton<IChatClient>(_ =>
{
  IChatClient chatClient = new OpenAIClient(apiKey)
    .GetChatClient(model)
    .AsIChatClient();
  return chatClient;
});

builder.Services.AddSingleton(new TokenBudgetService(tokensPerMinute: 20_000));

var app = builder.Build();
app.MapOpenApi();
app.MapScalarApiReference();

app.MapPost("/ask", async (
  AskRequest request,
  IChatClient chatClient,
  TokenBudgetService budget,
  CancellationToken cancellationToken) =>
{
  var estimatedInputTokens = TokenEstimator.Estimate(request.Prompt) + 40; // system prompt overhead
  var reservedOutputTokens = 400;
  var estimatedTotal = estimatedInputTokens + reservedOutputTokens;

  var lease = await budget.TryAcquireAsync(estimatedTotal, cancellationToken);
  if (!lease.IsAcquired)
  {
    return Results.Problem(
      statusCode: StatusCodes.Status429TooManyRequests,
      title: "Token budget exceeded",
      detail: $"Estimated {estimatedTotal} tokens but the current per-minute budget is exhausted.");
  }

  try
  {
    var messages = new[]
    {
      new ChatMessage(ChatRole.System, "You are a concise API assistant."),
      new ChatMessage(ChatRole.User, request.Prompt)
    };

    var options = new ChatOptions { MaxOutputTokens = reservedOutputTokens };
    var response = await chatClient.GetResponseAsync(messages, options, cancellationToken);

    return Results.Ok(new
    {
      answer = response.Text,
      estimatedInputTokens,
      reservedOutputTokens,
      estimatedTotal
    });
  }
  finally
  {
    lease.Dispose();
  }
});

app.Run();

public sealed record AskRequest(string Prompt);

public static class TokenEstimator
{
  public static int Estimate(string text)
  {
    if (string.IsNullOrWhiteSpace(text)) return 0;
    return (int)Math.Ceiling(text.Length / 4.0);
  }
}

public sealed class TokenBudgetService
{
  private readonly PartitionedRateLimiter<string> _limiter;

  public TokenBudgetService(int tokensPerMinute)
  {
    _limiter = PartitionedRateLimiter.Create<string, string>(_ =>
      RateLimitPartition.GetTokenBucketLimiter(
        partitionKey: "global-token-budget",
        factory: _ => new TokenBucketRateLimiterOptions
        {
          TokenLimit = tokensPerMinute,
          TokensPerPeriod = tokensPerMinute,
          ReplenishmentPeriod = TimeSpan.FromMinutes(1),
          AutoReplenishment = true,
          QueueLimit = 2_000,
          QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        }));
  }

  public ValueTask<RateLimitLease> TryAcquireAsync(int tokens, CancellationToken cancellationToken) =>
    _limiter.AcquireAsync("global-token-budget", permitCount: tokens, cancellationToken: cancellationToken);
}