using System.ClientModel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using FakeChatClientTool;
using RateLimiting;
using Scalar.AspNetCore;
using Serilog;
using System.Threading.RateLimiting;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>()!;

  FakeChatClient client = new(options);

  Log.Information("[CHAT CLIENT: FakeChatClient]");

  return client;
});

builder.Services.AddChatClient(services =>
{
  return services.GetRequiredService<FakeChatClient>();
});

builder.Services.AddRateLimiter(options =>
{
  RateLimitingOptions limitingOptions = builder.Configuration.GetSection("RateLimitingOptions")
    .Get<RateLimitingOptions>()!;

  options.OnRejected = async (context, cancellationToken) =>
  {
    Log.Warning("[API RATE LIMIT] Request was rejected before the endpoint ran");
    context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

    if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
    {
      int retryAfterSeconds = (int)Math.Ceiling(retryAfter.TotalSeconds);
      context.HttpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString();
    }

    await Results.Problem(
      title: "The request was rejected by the API rate limit - the provider was not called.",
      statusCode: StatusCodes.Status429TooManyRequests,
      extensions: new Dictionary<string, object?> { ["source"] = "api" })
      .ExecuteAsync(context.HttpContext);
  };

  // Add a fixed window rate limiter policy for /protected endpoint
  options.AddFixedWindowLimiter("api-fixed-window", fixedWindowOptions =>
  {
    fixedWindowOptions.PermitLimit = limitingOptions.PermitLimit;
    fixedWindowOptions.Window = limitingOptions.Window;
  });
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();
app.UseRateLimiter();

int httpRequestCount = 0;

app.MapPost("/chat/unprotected", ChatAsync)
  .WithName("UnprotectedChat")
  .WithSummary("Call the provider without API-level rate limiting.")
  .WithDescription("Excess requests reach the provider and return 429 with source: provider.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json")
  .ProducesProblem(StatusCodes.Status429TooManyRequests);

app.MapPost("/chat/protected", ChatAsync)
  .WithName("ProtectedChat")
  .WithSummary("Reject excess requests before calling the provider.")
  .WithDescription("Excess requests return 429 with Retry-After before the provider runs.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json")
  .ProducesProblem(StatusCodes.Status429TooManyRequests)
  .RequireRateLimiting("api-fixed-window");

async Task<IResult> ChatAsync(
  [FromBody] ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken)
{
  int httpRequestId = Interlocked.Increment(ref httpRequestCount);
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST #{HttpRequestId}] {Prompt}", httpRequestId, request.Message);

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync([new(ChatRole.User, request.Message)],
      cancellationToken: cancellationToken);
    Log.Information("[HTTP RESPONSE #{HttpRequestId}] [200 OK] {Answer}",
      httpRequestId, response.Text);

    return Results.Ok(new { answer = response.Text });
  }
  catch (ClientResultException exception) when (exception.Status == StatusCodes.Status429TooManyRequests)
  {
    Log.Error(
      "[HTTP RESPONSE #{HttpRequestId}] [429 Too Many Requests] Rejected by provider — {Message}",
      httpRequestId,
      exception.Message);

    return Results.Problem(
      title: "The AI provider rejected the request with 429 Too Many Requests.",
      detail: exception.Message,
      statusCode: StatusCodes.Status429TooManyRequests,
      extensions: new Dictionary<string, object?> { ["source"] = "provider" });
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
};

Log.Information("[SCENARIO: {Scenario}]", app.Services.GetRequiredService<FakeChatClient>().Scenario);

app.Run();
