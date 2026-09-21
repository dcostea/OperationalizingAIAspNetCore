using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using FakeChatClientTool;
using Polly.Timeout;
using Scalar.AspNetCore;
using Serilog;
using System.ClientModel;
using ResiliencyTimeoutRetry;
using ResiliencyMiddleware;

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

// Pipeline order (outermost → innermost):
//   Retry   — retries transient faults with exponential back-off
//   Timeout — bounds each individual attempt, so every retry is time-boxed
// Hybrid approach: MEAI chat-client middleware composition, Polly strategies inside.
// The retry layer handles Polly's TimeoutRejectedException from the inner timeout
// layer, so timed-out attempts are retried like transient server errors.
// ResiliencyOptions is only needed here, so it is read directly from configuration
// instead of being registered as its own DI singleton.
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  ResiliencyOptions options = configuration.GetSection("ResiliencyOptions")
    .Get<ResiliencyOptions>()!;
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  Microsoft.Extensions.Logging.ILogger retryLogger = loggerFactory.CreateLogger("Resilience.Retry");
  Microsoft.Extensions.Logging.ILogger timeoutLogger = loggerFactory.CreateLogger("Resilience.Timeout");
  return innerChatClient
    .AsBuilder()
      .UseRetry(options.MaxRetryAttempts, options.RetryBaseDelay, retryLogger)
      .UseTimeout(options.AttemptTimeout, timeoutLogger)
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
  catch (TimeoutRejectedException exception)
  {
    Log.Error("[HTTP RESPONSE #{HttpRequestId}] [504 Gateway Timeout] {Message}",
      httpRequestId, exception.Message);

    // Retries were exhausted and the per-attempt timeout fired on the final attempt.
    return Results.Problem(
      title: "Retries were exhausted and the final provider attempt timed out.",
      detail: exception.Message,
      statusCode: StatusCodes.Status504GatewayTimeout);
  }
  catch (ClientResultException exception)
  {
    int statusCode = exception.Status > 0
      ? exception.Status
      : StatusCodes.Status500InternalServerError;
    Log.Error(
      "[HTTP RESPONSE #{HttpRequestId}] [{StatusCode}] {Message}",
      httpRequestId,
      $"{statusCode} {ReasonPhrases.GetReasonPhrase(statusCode)}",
      exception.Message);

    return Results.Problem(
      title: "The AI provider returned an error response.",
      detail: exception.Message,
      statusCode: statusCode);
  }
})
  .WithName("Chat")
  .WithDescription("Returns a response from the chat client. Resiliency strategies are configured: retries with exponential back-off and per-attempt timeouts.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json")
  .ProducesProblem(StatusCodes.Status500InternalServerError)
  .ProducesProblem(StatusCodes.Status504GatewayTimeout);

app.MapGet("/stats", (FakeChatClient fakeChatClient) =>
    Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithDescription("Returns statistics from the fake chat client, including the number of requests received and the number of responses sent.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

Log.Information("[SCENARIO: {Scenario}]", app.Services.GetRequiredService<FakeChatClient>().Scenario);

app.Run();
