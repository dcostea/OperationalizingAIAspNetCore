using System.ClientModel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using ChatClientMiddleware;
using FakeChatClientKit;
using RateLimiting;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

// Downstream provider simulator — the thing we want to protect.
// Scenario=RequestRateLimited makes it enforce its own request quota and return 429.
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
  RateLimiterOptions options = configuration.GetSection("RateLimiterOptions")
    .Get<RateLimiterOptions>() ?? throw new InvalidOperationException("RateLimiterOptions section is missing.");

  return options;
});

// Pipeline (single strategy in this sample):
//   RateLimiter — shapes outbound calls to match the provider's own quota, rejecting
//                 locally BEFORE the provider is ever called once the local budget is spent.
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  RateLimiterOptions options = services.GetRequiredService<RateLimiterOptions>();
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  Microsoft.Extensions.Logging.ILogger rateLimiterLogger = loggerFactory.CreateLogger("Resilience.RateLimiter");

  return innerChatClient
    .AsBuilder()
      .UseRateLimiter(options.PermitLimit, options.Window, options.QueueLimit, rateLimiterLogger)
    .Build();
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  HttpContext httpContext,
  CancellationToken cancellationToken) =>
{
  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(request.Message,
      cancellationToken: cancellationToken);
    Log.Information("[OK] Chat request succeeded: {Answer}", response.Text);

    return Results.Ok(new { answer = response.Text });
  }
  catch (RateLimitRejectedException exception)
  {
    Log.Warning("[RATE LIMITER] Chat request rejected locally - the local budget is exhausted and the provider was NOT called: {Message}", exception.Message);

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
    Log.Error("[PROVIDER 429] Chat request reached the provider but was rejected - the local budget and the provider's quota are out of sync: {Message}", exception.Message);

    return Results.Problem(
      title: "The AI provider rejected the request - provider quota exhausted.",
      detail: exception.Message,
      statusCode: StatusCodes.Status429TooManyRequests);
  }
})
  .WithName("Chat")
  .WithSummary("Send a prompt to the rate-limit-protected IChatClient.");

app.MapGet("/stats", (FakeChatClient fakeChatClient) =>
    Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithSummary("Read the fake provider's call statistics.");

app.Run();
