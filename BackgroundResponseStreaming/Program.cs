using System.Collections.Concurrent;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using BackgroundResponseStreaming;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;
using Serilog.Events;

#pragma warning disable OPENAI001 // GetResponsesClient is experimental

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  OpenAIClient client = new(configuration["OpenAI:ApiKey"]!);
  return client.GetResponsesClient().AsIChatClient(configuration["OpenAI:ModelId"]!);
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

// In-memory store for streaming response state
ConcurrentDictionary<string, StreamingResponse> responses = new();

app.MapScalarApiReference();
app.MapOpenApi();
app.UseDefaultFiles();
app.UseStaticFiles();
app.Use(async (httpContext, next) =>
{
  bool isBackgroundRequest =
    httpContext.Request.Path.StartsWithSegments("/background");

  if (isBackgroundRequest)
  {
    Log.Information("[HTTP REQUEST] Browser -> API: {RequestMethod} {RequestPath}",
      httpContext.Request.Method,
      httpContext.Request.Path);
  }

  try
  {
    await next(httpContext);
  }
  finally
  {
    if (isBackgroundRequest)
    {
      Console.WriteLine("---");
    }
  }
});
app.UseSerilogRequestLogging(options =>
{
  options.MessageTemplate =
    "[HTTP REQUEST ENDED] {RequestMethod} {RequestPath} after {Elapsed:0.0} ms; response status {StatusCode}";
  options.GetLevel = (httpContext, _, _) =>
    httpContext.Request.Path.StartsWithSegments("/background")
      ? LogEventLevel.Information
      : LogEventLevel.Verbose;
});

app.MapPost("/background", async Task<IResult> (
  string message,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  if (string.IsNullOrWhiteSpace(message))
  {
    return TypedResults.Problem(
      statusCode: StatusCodes.Status400BadRequest,
      title: "A non-empty message is required.");
  }

  Log.Information("[SUBMIT] HTTP request received");

  // Phase 1: start provider work and capture its checkpoint before returning the SSE Location.
  StreamingResponse response = await ResumableResponseStream.CaptureContinuationTokenAsync(
    chatClient, message, cancellationToken);
  string id = Guid.NewGuid().ToString("N");
  string streamUrl = $"/background/{id}/stream";
  responses[id] = response;
  Log.Information("[ACCEPTED] Stream URL {StreamUrl}", streamUrl);

  return TypedResults.Accepted(streamUrl, new { id });
})
  .Produces(StatusCodes.Status202Accepted)
  .ProducesProblem(StatusCodes.Status400BadRequest)
  .WithSummary("Start a background response and return an SSE Location");

app.MapGet("/background/{id}/stream", IResult (
  string id,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  if (!responses.TryGetValue(id, out StreamingResponse? response))
  {
    return TypedResults.NotFound();
  }

  ResumableResponseStream responseStream = new(response, updated => responses[id] = updated);
  return TypedResults.ServerSentEvents(
    StreamResponseAsync(id, responseStream, chatClient, cancellationToken));
})
  .Produces<SseItem<string>>(StatusCodes.Status200OK, "text/event-stream")
  .Produces(StatusCodes.Status404NotFound)
  .WithSummary("Listen to or resume background response delivery over SSE");

async IAsyncEnumerable<SseItem<string>> StreamResponseAsync(
  string id,
  ResumableResponseStream responseStream,
  IChatClient chatClient,
  [EnumeratorCancellation] CancellationToken cancellationToken)
{
  Log.Information("[SSE OPENED] Browser delivery connected");

  try
  {
    // Resume provider updates from the checkpoint and deliver them over SSE.
    await foreach (SseItem<string> item in responseStream.ResumeResponseStreamAsync(chatClient, cancellationToken))
    {
      yield return item;
    }
  }
  finally
  {
    if (!responseStream.Response.IsCompleted)
    {
      Log.Information("[SSE STOPPED] Browser disconnected; response state retained for resume");
    }
  }

  // Release state only after provider completion and successful SSE enumeration.
  if (responseStream.Response.IsCompleted && responses.TryRemove(id, out _))
  {
    Log.Information("[REMOVED] Completed response state released");
  }
}

app.Run();

namespace BackgroundResponseStreaming
{
  public partial class Program;
}
