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

builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  OpenAIClient client = new(configuration["OpenAI:ApiKey"]!);
  return client.GetResponsesClient().AsIChatClient(configuration["OpenAI:ModelId"]!);
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

// In-memory store for background jobs
ConcurrentDictionary<string, BackgroundStreamJob> jobs = new();

app.MapScalarApiReference();
app.MapOpenApi();
app.UseDefaultFiles();
app.UseStaticFiles();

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

  Log.Information("[HTTP REQUEST] SUBMIT STREAM");

  BackgroundStreamJob job = new();
  await job.SaveAsync(chatClient, message, cancellationToken);
  string id = Guid.NewGuid().ToString("N");
  string streamUrl = $"/background/{id}/stream";
  jobs[id] = job;
  Log.Information("[BACKGROUND] ACCEPTED — stream URL {StreamUrl}", streamUrl);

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
  if (!jobs.TryGetValue(id, out BackgroundStreamJob? job))
  {
    return TypedResults.NotFound();
  }

  return TypedResults.ServerSentEvents(
    StreamJobAsync(id, job, chatClient, cancellationToken));
})
  .Produces<SseItem<string>>(StatusCodes.Status200OK, "text/event-stream")
  .Produces(StatusCodes.Status404NotFound)
  .WithSummary("Listen to or resume a background stream from its retained continuation token");

app.Run();

async IAsyncEnumerable<SseItem<string>> StreamJobAsync(
  string id,
  BackgroundStreamJob job,
  IChatClient chatClient,
  [EnumeratorCancellation] CancellationToken cancellationToken)
{
  await foreach (SseItem<string> item in job.StreamAsync(chatClient, cancellationToken))
  {
    yield return item;
  }

  if (job.IsCompleted && jobs.TryRemove(id, out _))
  {
    Log.Information("[BACKGROUND] REMOVED — completed response state released");
  }
}

namespace BackgroundResponseStreaming
{
  public partial class Program;
}
