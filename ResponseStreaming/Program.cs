using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;
using ILogger = Microsoft.Extensions.Logging.ILogger;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

// FakeChatClient
builder.Services.AddKeyedChatClient("FAKE", services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  return new FakeChatClient(configuration.GetSection("FakeChatClientOptions").Get<FakeChatClientOptions>()!);
});

// OpenAIClient
builder.Services.AddKeyedChatClient("OPENAI", services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  return new OpenAIClient(configuration["OpenAI:ApiKey"]!)
    .GetChatClient(configuration["OpenAI:ModelId"]!)
    .AsIChatClient();
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();
app.UseDefaultFiles();
app.UseStaticFiles();

int requestCount = 0;
app.MapGet("/stream", async (
  string message,
  string provider,
  IConfiguration configuration,
  HttpContext context,
  ILoggerFactory loggerFactory,
  CancellationToken cancellationToken) =>
{
  int requestId = Interlocked.Increment(ref requestCount);
  ILogger logger = loggerFactory.CreateLogger("Streaming");
  string selectedProvider = provider.ToUpperInvariant();
  if (selectedProvider is not ("FAKE" or "OPENAI"))
  {
    logger.LogInformation("[HTTP REQUEST #{RequestId}] REJECTED — unknown provider", requestId);
    await TypedResults.Problem(
        statusCode: StatusCodes.Status400BadRequest,
        title: "Unknown provider",
        detail: "Choose Fake or OpenAI.")
      .ExecuteAsync(context);
    return;
  }

  if (selectedProvider == "OPENAI"
    && (string.IsNullOrWhiteSpace(configuration["OpenAI:ApiKey"])
      || string.IsNullOrWhiteSpace(configuration["OpenAI:ModelId"])))
  {
    logger.LogWarning("[HTTP REQUEST #{RequestId}] REJECTED — OpenAI is not configured", requestId);
    await TypedResults.Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable,
        title: "OpenAI is not configured",
        detail: "Configure OpenAI:ApiKey and OpenAI:ModelId on the server, then restart the app.")
      .ExecuteAsync(context);
    return;
  }

  IChatClient chatClient = context.RequestServices.GetRequiredKeyedService<IChatClient>(selectedProvider);
  logger.LogInformation("[HTTP REQUEST #{RequestId}] STREAM — {Provider}", requestId, selectedProvider);
  try
  {
    await TypedResults.ServerSentEvents(StreamAsync(chatClient, message, logger, requestId, cancellationToken))
      .ExecuteAsync(context);
  }
  catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
  {
    // The caller disconnected. Cleanup has run; there is no connection left for a problem response.
  }
})
  .Produces<SseItem<string>>(StatusCodes.Status200OK, "text/event-stream")
  .ProducesProblem(StatusCodes.Status400BadRequest)
  .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
  .WithName("Stream")
  .WithSummary("Stream AI text")
  .WithDescription("Require message and provider (Fake or OpenAI); forward text as SSE without collecting the full answer or adding an application queue. Unconfigured OpenAI returns 503 before streaming.");

app.Run();

static async IAsyncEnumerable<SseItem<string>> StreamAsync(
  IChatClient chatClient,
  string message,
  ILogger logger,
  int requestId,
  [EnumeratorCancellation] CancellationToken cancellationToken)
{
  int chunks = 0;
  bool completed = false;
  try
  {
    await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync(
      [new(ChatRole.User, message)], cancellationToken: cancellationToken))
    {
      cancellationToken.ThrowIfCancellationRequested();
      if (string.IsNullOrEmpty(update.Text)) continue;

      chunks++;
      yield return new SseItem<string>(update.Text);
    }

    cancellationToken.ThrowIfCancellationRequested();
    completed = true;
    logger.LogInformation("[STREAM #{RequestId}] COMPLETED — {Chunks} chunks", requestId, chunks);
    yield return new SseItem<string>(string.Empty, eventType: "completed");
  }
  finally
  {
    if (!completed)
    {
      logger.LogWarning("[STREAM #{RequestId}] {Outcome} — {Chunks} chunks sent",
        requestId, cancellationToken.IsCancellationRequested ? "CANCELLED" : "INTERRUPTED", chunks);
    }
  }
}

namespace ResponseStreaming
{
  public partial class Program;
}
