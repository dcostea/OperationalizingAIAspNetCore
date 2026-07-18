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
app.MapPost("/background", async (string message) =>
{
  string id = Guid.NewGuid().ToString("N");

  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.User, message)], new() { AllowBackgroundResponses = true });

  jobs[id] = new BackgroundJob(id, response.ContinuationToken) { Text = response.Text };

  return Results.Accepted($"/background/{id}", new { id });
});

/// <summary>Returns the current status. If still polling, advances one step per request.</summary>
app.MapGet("/background/{id}", async (string id) =>
{
  if (!jobs.TryGetValue(id, out BackgroundJob? job))
    return Results.NotFound();

  if (job.ContinuationToken is not null)
  {
    job.Attempts++;

    ChatResponse response = await chatClient.GetResponseAsync(
      [], new() { ContinuationToken = job.ContinuationToken });

    // Update the job with the new continuation token and any new text.
    job.ContinuationToken = response.ContinuationToken;
    job.Text = response.Text;
  }

  return Results.Ok(new
  {
    Status = job.ContinuationToken is null ? "Completed" : "Polling",
    job.Text,
    job.Attempts
  });
});

app.Run();

/// <summary>In-memory representation of a background job.</summary>
class BackgroundJob(string id, ResponseContinuationToken? continuationToken)
{
  public string Id { get; } = id;
  public string? Text { get; set; }
  public int Attempts { get; set; }
  public ResponseContinuationToken? ContinuationToken { get; set; } = continuationToken;
}
