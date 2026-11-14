using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using FakeChatClientTool;
using Polly.Timeout;
using Scalar.AspNetCore;
using Serilog;
using System.ClientModel;
using ResiliencyTimeout;
using ResiliencyMiddleware;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

// Fake chat client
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
//   Timeout — bounds the provider attempt
// Hybrid approach: MEAI chat-client middleware composition, Polly strategies inside.
// ResiliencyOptions is only needed here, so it is read directly from configuration
// instead of being registered as its own DI singleton.

// Add a typed IChatClient that resolves to the singleton FakeChatClient,
// but with a timeout strategy applied.
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  ResiliencyOptions options = configuration.GetSection("ResiliencyOptions")
    .Get<ResiliencyOptions>()!;
  Microsoft.Extensions.Logging.ILogger timeoutLogger = services.GetRequiredService<ILoggerFactory>()
    .CreateLogger("Resilience.Timeout");

  return innerChatClient
    .AsBuilder()
      .UseTimeout(options.AttemptTimeout, timeoutLogger)
    .Build();
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();
int httpRequestCount = 0;

app.MapPost("/chat", async (
  ChatDomain.ChatRequest request,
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

    return Results.Problem(
      title: "The local timeout strategy stopped the request while waiting for the AI provider.",
      detail: exception.Message,
      statusCode: StatusCodes.Status504GatewayTimeout);
  }
  catch (ClientResultException exception)
  {
    int statusCode = exception.Status > 0
      ? exception.Status
      : StatusCodes.Status500InternalServerError;
    Log.Error(
      "[HTTP RESPONSE #{HttpRequestId}] [{StatusCode}] Failed — {Message}",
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
  .WithDescription("Returns a response from the chat client. A timeout strategy is configured to bound the provider attempt.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json")
  .ProducesProblem(StatusCodes.Status500InternalServerError)
  .ProducesProblem(StatusCodes.Status504GatewayTimeout);

app.MapGet("/stats", (FakeChatClient fakeChatClient) => Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithDescription("Returns the stats from the fake chat client, including the number of requests and responses.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

Log.Information("[SCENARIO: {Scenario}]", app.Services.GetRequiredService<FakeChatClient>().Scenario);

app.Run();
