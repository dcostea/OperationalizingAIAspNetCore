using System.ClientModel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using FakeChatClientTool;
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

builder.Services.AddSingleton<IChatClient>(serviceProvider =>
  serviceProvider.GetRequiredService<FakeChatClient>());

builder.Services.AddRateLimiter(options =>
{
  RateLimiting.RateLimiterOptions limiterOptions = builder.Configuration.GetSection("RateLimiterOptions")
    .Get<RateLimiting.RateLimiterOptions>() ?? throw new InvalidOperationException("RateLimiterOptions section is missing.");

  options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
  options.OnRejected = async (context, cancellationToken) =>
  {
    Log.Warning("[API RATE LIMIT] Request was rejected before the endpoint ran");
    context.HttpContext.Response.ContentType = "text/html";
    await context.HttpContext.Response.WriteAsync(
      "<h1>429 Too Many Requests</h1><p>The API rate limit was exceeded.</p>",
      cancellationToken);
  };

  options.AddFixedWindowLimiter("fixed", fixedWindowOptions =>
  {
    fixedWindowOptions.PermitLimit = limiterOptions.PermitLimit;
    fixedWindowOptions.Window = limiterOptions.Window;
    fixedWindowOptions.QueueLimit = limiterOptions.QueueLimit;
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
  .WithSummary("Send a prompt without API-level rate limiting.");

app.MapPost("/chat/protected", ChatAsync)
  .WithName("ProtectedChat")
  .WithSummary("Send a prompt with API-level rate limiting.")
  .RequireRateLimiting("fixed");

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
    Log.Information("[HTTP RESPONSE #{HttpRequestId}] [200 OK] [FINISH REASON: {FinishReason}] {Answer}",
      httpRequestId, response.FinishReason?.ToString().ToLowerInvariant(), response.Text);

    return Results.Ok(new { answer = response.Text, finish_reason = response.FinishReason });
  }
  catch (ClientResultException exception) when (exception.Status == StatusCodes.Status429TooManyRequests)
  {
    Log.Error(
      "[HTTP RESPONSE #{HttpRequestId}] [429 Too Many Requests] Rejected by provider — {Message}",
      httpRequestId,
      exception.Message);

    return Results.Content(
      "<h1>429 Too Many Requests</h1><p>The AI provider quota is exhausted.</p>",
      "text/html",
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
};

app.MapGet("/stats", (FakeChatClient fakeChatClient) =>
    Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithSummary("Compare HTTP requests with provider calls to verify local rate limiting.");

Log.Information("[SCENARIO: {Scenario}]", app.Services.GetRequiredService<FakeChatClient>().Scenario);

app.Run();
