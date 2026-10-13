using System.Collections.Concurrent;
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

// In-memory store for polling responses
ConcurrentDictionary<string, PollingResponse> responses = new();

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

  // Ask the provider to continue long-running work independently of this HTTP request.
  ChatOptions chatOptions = new() { AllowBackgroundResponses = true };

  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.User, message)],
    chatOptions,
    cancellationToken);

  string id = Guid.NewGuid().ToString("N");
  string statusUrl = $"/background/{id}";

  // Store the initial text and continuation token when the provider returns one.
  responses[id] = new(response.ContinuationToken, response.Text);

  if (response.ContinuationToken is not null)
  {
    Log.Information("[CONTINUATION SAVED] Initial provider continuation retained");
  }
  Log.Information(response.ContinuationToken is not null
    ? "[ACCEPTED] Background work continues; poll {StatusUrl}"
    : "[ACCEPTED] Result already complete; retrieve it once from {StatusUrl}",
    statusUrl);

  // Return 202 and Location so the caller polls API-owned state instead of holding this request open.
  Log.Information("[HTTP RESPONSE] POST /background — 202 Accepted");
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
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST] GET /background/{Id}", id);

  if (!responses.TryGetValue(id, out PollingResponse? pollingResponse))
  {
    Log.Information("[HTTP RESPONSE] GET /background/{Id} — 404 Not Found", id);
    return TypedResults.NotFound();
  }

  if (pollingResponse.ContinuationToken is not null)
  {
    // The provider may return a new continuation token or a completed response.
    ChatResponse response = await chatClient.GetResponseAsync(
      [],
      new() { ContinuationToken = pollingResponse.ContinuationToken },
      cancellationToken);

    // Update the stored text and continuation token atomically to avoid race conditions.   
    responses.TryUpdate(id, pollingResponse with { ContinuationToken = response.ContinuationToken, Text = response.Text }, pollingResponse);
    if (!responses.TryGetValue(id, out pollingResponse))
    {
      Log.Information("[HTTP RESPONSE] GET /background/{Id} — 410 Gone", id);
      return TypedResults.StatusCode(StatusCodes.Status410Gone);
    }
  }
  var result = new
  {
    Status = pollingResponse.ContinuationToken is null ? "Completed" : "InProgress",
    pollingResponse.Text
  };
  // Completion is a one-time result: remove API state before returning the final response.
  if (pollingResponse.ContinuationToken is null && responses.TryRemove(id, out _))
  {
    Log.Information("[COMPLETED] Final result ready; one-time state released");
  }

  Log.Information("[HTTP RESPONSE] GET /background/{Id} — 200 OK — {Status}", id, result.Status);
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
