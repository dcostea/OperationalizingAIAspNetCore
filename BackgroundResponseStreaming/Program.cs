using System.Collections.Concurrent;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using BackgroundResponseStreaming;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;

#pragma warning disable OPENAI001 // GetResponsesClient is experimental

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

// OpenAIClient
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

app.MapPost("/background", async Task<IResult> (
  string message,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST] POST /background");

  if (string.IsNullOrWhiteSpace(message))
  {
    Log.Information("[HTTP RESPONSE] POST /background — 400 Bad Request");
    return TypedResults.Problem(
      statusCode: StatusCodes.Status400BadRequest,
      title: "A non-empty message is required.");
  }

  // Phase 1: start provider work and capture its checkpoint before returning the SSE Location.
  StreamingResponse response = await ResumableResponseStream.CaptureContinuationTokenAsync(
    chatClient, message, cancellationToken);
  string id = Guid.NewGuid().ToString("N");
  string streamUrl = $"/background/{id}/stream";
  responses[id] = response;
  Log.Information(response.IsCompleted
    ? "[ACCEPTED] Result already complete; stream it once from {StreamUrl}"
    : "[ACCEPTED] Background work continues; stream from {StreamUrl}",
    streamUrl);

  Log.Information("[HTTP RESPONSE] POST /background — 202 Accepted");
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
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST] GET /background/{Id}/stream", id);

  if (!responses.TryGetValue(id, out StreamingResponse? response))
  {
    Log.Information("[HTTP RESPONSE] GET /background/{Id}/stream — 404 Not Found", id);
    return TypedResults.NotFound();
  }

  ResumableResponseStream responseStream = new(response, updated => responses[id] = updated);
  Log.Information("[HTTP RESPONSE] GET /background/{Id}/stream — 200 OK — SSE started", id);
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
  Log.Information(responseStream.Response.IsCompleted
    ? "[SSE OPENED] Delivering saved final response"
    : "[SSE OPENED] Resuming provider response from saved continuation");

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
      Log.Information("[SSE STOPPED] Delivery stopped; continuation retained for resume");
    }
  }

  // Release state only after provider completion and successful SSE enumeration.
  if (responseStream.Response.IsCompleted && responses.TryRemove(id, out _))
  {
    Log.Information("[COMPLETED] Final SSE event delivered; response state released");
  }
}

app.Run();

namespace BackgroundResponseStreaming
{
  public partial class Program;
}
