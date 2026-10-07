using System.Net.ServerSentEvents;
using ResponseStreamingBackpressureCancellation;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using ILogger = Microsoft.Extensions.Logging.ILogger;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;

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
  CancellationToken cancellationToken,
  bool slowConsumer = false) =>
{
  int requestId = Interlocked.Increment(ref requestCount);
  ILogger logger = loggerFactory.CreateLogger("Streaming");
  string selectedProvider = provider.ToUpperInvariant();
  if (selectedProvider is not ("FAKE" or "OPENAI"))
  {
    logger.LogInformation("[HTTP REQUEST #{RequestId}] REJECTED — unknown provider", requestId);
    await TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
      title: "Unknown provider", detail: "Choose Fake or OpenAI.").ExecuteAsync(context);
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
  StreamingOptions options = configuration.GetSection("Streaming").Get<StreamingOptions>()!;
  logger.LogInformation(
    "[HTTP REQUEST #{RequestId}] STREAM — {Provider}; slowConsumer={SlowConsumer}; capacity={Capacity}; delay={DelayMs}ms",
    requestId, selectedProvider, slowConsumer, options.ChannelCapacity, options.SlowConsumerDelayMs);
  try
  {
    await TypedResults.ServerSentEvents(BoundedChatStream.StreamAsync(
      chatClient, message, slowConsumer, options, logger, requestId, cancellationToken)).ExecuteAsync(context);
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
  .WithSummary("Stream with backpressure and cancellation")
  .WithDescription("Require message and provider (Fake or OpenAI); cancel in the webpage and use the numbered logs to confirm request cancellation and producer cleanup. Unconfigured OpenAI returns 503 before streaming.");

app.Run();

namespace ResponseStreamingBackpressureCancellation
{
  public partial class Program;
}
