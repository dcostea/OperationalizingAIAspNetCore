using Microsoft.AspNetCore.RateLimiting;
using FakeChatClientKit;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;

/*
This sample protects the endpoint proactively with the built-in ASP.NET Core rate limiter.
It is the easiest way to stop aggressive traffic before it reaches the downstream provider.

When to use
Your provider gives you a requests-per-minute quota.

You want predictable behavior and prefer a clear 429 over hidden queueing.

Your callers can retry later.

Why it helps
If 200 users hit the endpoint at once, your app does not blindly forward all requests upstream. It fails fast at the API edge and protects the downstream client.
 */

var builder = WebApplication.CreateBuilder(args);

Log.Logger = new LoggerConfiguration()
  .MinimumLevel.Information()
  .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
  .MinimumLevel.Override("Microsoft.AspNetCore.Hosting.Diagnostics", Serilog.Events.LogEventLevel.Warning)
  .MinimumLevel.Override("Microsoft.AspNetCore.Routing.EndpointMiddleware", Serilog.Events.LogEventLevel.Warning)
  .MinimumLevel.Override("Microsoft.AspNetCore.Http.Result", Serilog.Events.LogEventLevel.Warning)
  .MinimumLevel.Override("Microsoft.WebTools", Serilog.Events.LogEventLevel.Warning)
  .WriteTo.Console(outputTemplate: "{Timestamp:HH:mm:ss} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
  .CreateLogger();

builder.Host.UseSerilog();

builder.Services.AddOpenApi();

// This scenario configures the downstream fake provider to simulate request-rate 429s.
// In this sample, the ASP.NET Core limiter is expected to reject aggressive traffic first.
FakeChatClientScenario activeScenario = FakeChatClientScenario.RequestRateLimited;

// Downstream provider simulator. This is the thing we want to protect.
builder.Services.AddFakeChatClient(options =>
{
  options.Scenario = activeScenario;
  options.LatencyMs = 700;
  options.RequestLimitPerMinute = 20;
});

// Proactive API-edge protection: fail fast before requests reach the downstream provider.
builder.Services.AddRateLimiter(options =>
{
  options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

  options.AddFixedWindowLimiter("ai-rpm", limiterOptions =>
  {
    limiterOptions.PermitLimit = 20;              // max 20 requests / minute at the API edge
    limiterOptions.Window = TimeSpan.FromMinutes(1);
    limiterOptions.QueueLimit = 0;                // fail fast instead of queueing
    limiterOptions.AutoReplenishment = true;
  });
});

var app = builder.Build();

ILogger<Program> logger = app.Services.GetRequiredService<ILogger<Program>>();

logger.LogInformation(
  "RateLimiting sample started. Proactive API-edge limiter is active with PermitLimit={PermitLimit} requests per minute. Downstream fake provider scenario={Scenario}.",
  20,
  activeScenario);

// Key proactive element: the built-in ASP.NET Core limiter runs before the endpoint.
app.UseRateLimiter();
app.MapOpenApi();
app.MapScalarApiReference();

// This endpoint shows the happy path when the request survives the proactive limiter.
app.MapPost("/ask", async (
  AskRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  string prompt = string.IsNullOrWhiteSpace(request.Prompt)
    ? "Tell me a joke."
    : request.Prompt;

  ChatMessage[] messages =
  [
    new ChatMessage(ChatRole.System, "You are a concise API assistant."),
    new ChatMessage(ChatRole.User, prompt)
  ];

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(messages, cancellationToken: cancellationToken);

    logger.LogInformation(
      "Request passed the proactive limiter and reached the downstream provider successfully. Scenario={Scenario}.",
      activeScenario);

    return Results.Ok(new AskResponse(
      Answer: response.Text ?? string.Empty,
      ProactiveRateLimited: false,
      DownstreamRateLimited: false,
      TimestampUtc: DateTimeOffset.UtcNow,
      Scenario: activeScenario.ToString()));
  }
  catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
  {
    logger.LogWarning(
      "Request passed the proactive limiter but the downstream provider still returned 429. Scenario={Scenario}. ErrorSource={ErrorSource}.",
      activeScenario,
      ex.Message);

    return Results.Json(new AskResponse(
      Answer: string.Empty,
      ProactiveRateLimited: false,
      DownstreamRateLimited: true,
      TimestampUtc: DateTimeOffset.UtcNow,
      Scenario: activeScenario.ToString(),
      ErrorSource: $"fake-provider: {ex.Message}"),
      statusCode: StatusCodes.Status429TooManyRequests);
  }
})
.RequireRateLimiting("ai-rpm");

// The ASP.NET Core rate limiter rejects the request before the endpoint runs.
// This middleware runs after the rest of the pipeline and only rewrites the final
// 429 response into a clearer demo payload that explains the request was blocked
// proactively at the API edge rather than by the downstream provider.
app.Use(async (context, next) =>
{
  await next();

  if (context.Response.StatusCode == StatusCodes.Status429TooManyRequests && !context.Response.HasStarted)
  {
    logger.LogWarning(
      "Request was rejected proactively at the API edge by ASP.NET Core rate limiting before the downstream provider was called. Scenario={Scenario}.",
      activeScenario);

    await context.Response.WriteAsJsonAsync(new AskResponse(
      Answer: string.Empty,
      ProactiveRateLimited: true,
      DownstreamRateLimited: false,
      TimestampUtc: DateTimeOffset.UtcNow,
      Scenario: activeScenario.ToString(),
      ErrorSource: "aspnetcore-rate-limiter: request rejected before reaching the downstream provider"));
  }
});

app.Run();

public sealed record AskRequest(string? Prompt);

public sealed record AskResponse(
  string Answer,
  bool ProactiveRateLimited,
  bool DownstreamRateLimited,
  DateTimeOffset TimestampUtc,
  string Scenario,
  string? ErrorSource = null);
