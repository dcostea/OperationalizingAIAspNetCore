using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;
using System.Collections.Concurrent;

#pragma warning disable OPENAI001 // GetResponsesClient is experimental

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

string model = builder.Configuration["OpenAI:ModelId"]
  ?? throw new InvalidOperationException("OpenAI:ModelId configuration is missing.");
string apiKey = builder.Configuration["OpenAI:ApiKey"]
  ?? throw new InvalidOperationException("OpenAI:ApiKey configuration is missing.");

builder.Services.AddChatClient(_ => new OpenAIClient(apiKey)
  .GetResponsesClient()
  .AsIChatClient(model));

ConcurrentDictionary<string, BackgroundJob> jobs = new();

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapPost("/background", async (
  string message,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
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

app.MapGet("/background/{id}", async (
  string id,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  if (!jobs.TryGetValue(id, out BackgroundJob? job))
  {
    return Results.NotFound();
  }

  if (job.ContinuationToken is not null)
  {
    ChatResponse response = await chatClient.GetResponseAsync(
      [],
      new() { ContinuationToken = job.ContinuationToken },
      cancellationToken);

    job.ContinuationToken = response.ContinuationToken;
    job.Text = response.Text;
  }

  return Results.Ok(new
  {
    Status = job.ContinuationToken is null ? "Completed" : "InProgress",
    job.Text
  });
});

Log.Information("[CHAT CLIENT: OpenAI]");

app.Run();

class BackgroundJob(ResponseContinuationToken? continuationToken)
{
  public string? Text { get; set; }
  public ResponseContinuationToken? ContinuationToken { get; set; } = continuationToken;
}
