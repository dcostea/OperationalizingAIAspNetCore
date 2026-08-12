using Microsoft.Extensions.AI;
using OpenAI;
using System.Collections.Concurrent;

#pragma warning disable OPENAI001 // GetResponsesClient is experimental
#pragma warning disable MEAI001  // AllowBackgroundResponses and ContinuationToken are experimental

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

string model = builder.Configuration["OpenAI:ModelId"]
  ?? throw new InvalidOperationException("OpenAI:ModelId configuration is missing.");
string apiKey = builder.Configuration["OpenAI:ApiKey"]
  ?? throw new InvalidOperationException("OpenAI:ApiKey configuration is missing.");

IChatClient chatClient = new OpenAIClient(apiKey)
  .GetResponsesClient()
  .AsIChatClient(model);

ConcurrentDictionary<string, BackgroundJob> jobs = new();

WebApplication app = builder.Build();
app.UseHttpsRedirection();
app.UseDefaultFiles();
app.UseStaticFiles();

/// <summary>Triggers a background AI response and returns 202 Accepted with a status URL.</summary>
app.MapPost("/background", async (string message, CancellationToken cancellationToken) =>
{
  if (string.IsNullOrWhiteSpace(message))
  {
    return Results.BadRequest(new { error = "A non-empty message is required." });
  }

  string id = Guid.NewGuid().ToString("N");

  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.User, message)],
    new() { AllowBackgroundResponses = true },
    cancellationToken);

  jobs[id] = new BackgroundJob(response.ContinuationToken) { Text = response.Text };

  return Results.Accepted($"/background/{id}", new { id });
});

/// <summary>Returns the current status. If still polling, advances one step per request.</summary>
app.MapGet("/background/{id}", async (string id, HttpContext httpContext, CancellationToken cancellationToken) =>
{
  if (!jobs.TryGetValue(id, out BackgroundJob? job))
    return Results.NotFound();

  await job.Gate.WaitAsync(cancellationToken);
  try
  {
    if (job.ContinuationToken is not null)
    {
      job.PollCount++;

      ChatResponse response = await chatClient.GetResponseAsync(
        [],
        new() { ContinuationToken = job.ContinuationToken },
        cancellationToken);

      job.ContinuationToken = response.ContinuationToken;
      job.Text = response.Text;
    }

    if (job.ContinuationToken is not null)
    {
      httpContext.Response.Headers.RetryAfter = "1";
    }

    return Results.Ok(new
    {
      Status = job.ContinuationToken is null ? "Completed" : "InProgress",
      job.Text,
      job.PollCount
    });
  }
  finally
  {
    job.Gate.Release();
  }
});

app.Run();

/// <summary>In-memory representation of a background job.</summary>
class BackgroundJob(ResponseContinuationToken? continuationToken)
{
  public string? Text { get; set; }
  public int PollCount { get; set; }
  public ResponseContinuationToken? ContinuationToken { get; set; } = continuationToken;
  public SemaphoreSlim Gate { get; } = new(1, 1);
}
