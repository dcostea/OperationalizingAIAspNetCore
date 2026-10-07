using System.Collections.Concurrent;
using System.Net.ServerSentEvents;
using BackgroundResponseStreaming;
using Microsoft.Extensions.AI;
using ILogger = Microsoft.Extensions.Logging.ILogger;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;

#pragma warning disable OPENAI001 // GetResponsesClient is experimental

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddKeyedChatClient("FAKE", services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  return new FakeBackgroundStreamingChatClient(
    configuration.GetSection("FakeChatClientOptions").Get<FakeBackgroundChatClientOptions>()!);
});

builder.Services.AddKeyedChatClient("OPENAI", services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  return new OpenAIClient(configuration["OpenAI:ApiKey"]!)
    .GetResponsesClient()
    .AsIChatClient(configuration["OpenAI:ModelId"]!);
});

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
WebApplication app = builder.Build();
ConcurrentDictionary<string, BackgroundStreamJob> jobs = new();
int requestCount = 0;

app.UseExceptionHandler(new ExceptionHandlerOptions
{
  StatusCodeSelector = exception => exception is BadHttpRequestException badRequest
    ? badRequest.StatusCode
    : StatusCodes.Status500InternalServerError
});
app.MapScalarApiReference();
app.MapOpenApi();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapPost("/background", async Task<IResult> (
  string message,
  string provider,
  HttpContext context,
  IConfiguration configuration,
  ILoggerFactory loggerFactory,
  CancellationToken cancellationToken) =>
{
  if (string.IsNullOrWhiteSpace(message))
  {
    return TypedResults.Problem(
      statusCode: StatusCodes.Status400BadRequest,
      title: "A non-empty message is required.");
  }

  string selectedProvider = provider.ToUpperInvariant();
  if (selectedProvider is not ("FAKE" or "OPENAI"))
  {
    return TypedResults.Problem(
      statusCode: StatusCodes.Status400BadRequest,
      title: "Unknown provider",
      detail: "Choose Fake or OpenAI.");
  }

  if (selectedProvider == "OPENAI"
    && (string.IsNullOrWhiteSpace(configuration["OpenAI:ApiKey"])
      || string.IsNullOrWhiteSpace(configuration["OpenAI:ModelId"])))
  {
    return TypedResults.Problem(
      statusCode: StatusCodes.Status503ServiceUnavailable,
      title: "OpenAI is not configured",
      detail: "Configure OpenAI:ApiKey and OpenAI:ModelId on the server, then restart the app.");
  }

  int requestId = Interlocked.Increment(ref requestCount);
  ILogger logger = loggerFactory.CreateLogger("Background");
  IChatClient chatClient = context.RequestServices.GetRequiredKeyedService<IChatClient>(selectedProvider);
  logger.LogInformation("[HTTP REQUEST #{RequestId}] SUBMIT STREAM — {Provider}", requestId, selectedProvider);

  BackgroundStreamJob job = new(requestId, selectedProvider);
  await job.StartAsync(chatClient, message, cancellationToken);
  string id = Guid.NewGuid().ToString("N");
  string streamUrl = $"/background/{id}/stream";
  jobs[id] = job;
  logger.LogInformation("[BACKGROUND #{RequestId}] ACCEPTED — {Provider}; stream URL {StreamUrl}",
    requestId, selectedProvider, streamUrl);

  return TypedResults.Accepted(streamUrl, new { id });
})
  .Produces(StatusCodes.Status202Accepted)
  .ProducesProblem(StatusCodes.Status400BadRequest)
  .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
  .WithSummary("Start a streaming background response")
  .WithDescription("Returns 202 Accepted and an SSE Location. The provider continuation checkpoint stays in the API.");

app.MapGet("/background/{id}/stream", async (
  string id,
  HttpContext context,
  ILoggerFactory loggerFactory,
  CancellationToken cancellationToken) =>
{
  if (!jobs.TryGetValue(id, out BackgroundStreamJob? job))
  {
    await TypedResults.NotFound().ExecuteAsync(context);
    return;
  }

  ILogger logger = loggerFactory.CreateLogger("Background");
  IChatClient? chatClient = job.IsCompleted
    ? null
    : context.RequestServices.GetRequiredKeyedService<IChatClient>(job.Provider);
  try
  {
    await TypedResults.ServerSentEvents(job.ReadAsync(chatClient, logger, cancellationToken)).ExecuteAsync(context);
    if (job.CompletionDelivered && jobs.TryRemove(id, out _))
    {
      logger.LogInformation("[BACKGROUND #{RequestId}] REMOVED — completed stream state released", job.RequestId);
    }
  }
  catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
  {
    // Stop this listener, not the provider-owned background operation.
  }
  catch (Exception) when (context.Response.HasStarted)
  {
    logger.LogWarning("[BACKGROUND #{RequestId}] STREAM INTERRUPTED — checkpoint retained", job.RequestId);
    context.Abort();
  }
})
  .Produces<SseItem<string>>(StatusCodes.Status200OK, "text/event-stream")
  .Produces(StatusCodes.Status404NotFound)
  .WithSummary("Listen to or resume a background stream")
  .WithDescription("Starts from the retained checkpoint. A snapshot restores saved text before new deltas.");

app.Run();

namespace BackgroundResponseStreaming
{
  public partial class Program;
}
