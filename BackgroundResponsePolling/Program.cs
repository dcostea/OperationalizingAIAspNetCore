using System.Collections.Concurrent;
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
ConcurrentDictionary<string, BackgroundJob> jobs = new();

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

  Log.Information("[HTTP REQUEST] SUBMIT");

  ChatOptions chatOptions = new() { AllowBackgroundResponses = true };

  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.User, message)],
    chatOptions,
    cancellationToken);

  string id = Guid.NewGuid().ToString("N");
  string statusUrl = $"/background/{id}";

  // Store the job with its continuation token and initial text
  jobs[id] = new(response.ContinuationToken, response.Text);
  if (response.ContinuationToken is not null)
  {
    Log.Information("[BACKGROUND] CONTINUATION TOKEN SAVED — provider response continues in background");
  }
  else
  {
    Log.Information("[BACKGROUND] PROVIDER RESPONSE COMPLETED — result ready");
  }
  Log.Information("[BACKGROUND] ACCEPTED — status URL {StatusUrl}", statusUrl);

  return TypedResults.Accepted(statusUrl, new { id });
})
  .Produces(StatusCodes.Status202Accepted)
  .ProducesProblem(StatusCodes.Status400BadRequest)
  .WithSummary("Start a background response and return a Location for polling");

app.MapGet("/background/{id}", async Task<IResult> (
  string id,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  if (!jobs.TryGetValue(id, out BackgroundJob? job))
  {
    return TypedResults.NotFound();
  }

  // If the job has a continuation token, poll for the next chunk of text
  if (job.ContinuationToken is not null)
  {
    Log.Information("[BACKGROUND] POLL FROM CONTINUATION TOKEN");
    ChatResponse response = await chatClient.GetResponseAsync(
      [],
      new() { ContinuationToken = job.ContinuationToken },
      cancellationToken);

    jobs.TryUpdate(id, job with { ContinuationToken = response.ContinuationToken, Text = response.Text }, job);
    if (!jobs.TryGetValue(id, out job))
    {
      return TypedResults.StatusCode(StatusCodes.Status410Gone);
    }

    Log.Information("[BACKGROUND] {Status}", job.ContinuationToken is null
      ? "PROVIDER RESPONSE COMPLETED — result ready"
      : "IN PROGRESS — continuation token retained for next poll");
  }
  var result = new
  {
    Status = job.ContinuationToken is null ? "Completed" : "InProgress",
    job.Text
  };
  if (job.ContinuationToken is null && jobs.TryRemove(id, out _))
  {
    Log.Information("[BACKGROUND] REMOVED — completed job state released");
  }

  return TypedResults.Ok(result);
})
  .Produces(StatusCodes.Status200OK)
  .Produces(StatusCodes.Status404NotFound)
  .Produces(StatusCodes.Status410Gone)
  .WithSummary("Poll background response status and consume the completed result");

app.Run();

namespace BackgroundResponsePolling
{
  public partial class Program;
}
