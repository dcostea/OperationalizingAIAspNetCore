using System.Collections.Concurrent;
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

// In-memory store for polling responses
ConcurrentDictionary<string, PollingResponse> responses = new();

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
    Log.Information("[HTTP REQUEST] {RequestMethod} {RequestPath}",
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
    "[HTTP RESPONSE] {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0} ms";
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
    Log.Information("[CONTINUATION SAVED] Provider response continues in background");
  }
  else
  {
    Log.Information("[COMPLETED] Provider response result ready");
  }
  Log.Information("[ACCEPTED] Status URL {StatusUrl}", statusUrl);

  // Return 202 and Location so the caller polls API-owned state instead of holding this request open.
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
  if (!responses.TryGetValue(id, out PollingResponse? pollingResponse))
  {
    return TypedResults.NotFound();
  }

  Log.Information("[POLL] Status requested");

  // Advance the same provider response from its retained continuation token; do not submit again.
  if (pollingResponse.ContinuationToken is not null)
  {
    Log.Information("[RESUME] Check provider from continuation token");
    ChatResponse response = await chatClient.GetResponseAsync(
      [],
      new() { ContinuationToken = pollingResponse.ContinuationToken },
      cancellationToken);

    responses.TryUpdate(id, pollingResponse with { ContinuationToken = response.ContinuationToken, Text = response.Text }, pollingResponse);
    if (!responses.TryGetValue(id, out pollingResponse))
    {
      return TypedResults.StatusCode(StatusCodes.Status410Gone);
    }

    Log.Information(pollingResponse.ContinuationToken is null
      ? "[COMPLETED] Provider response result ready"
      : "[IN PROGRESS] Continuation token retained for next poll");
  }
  var result = new
  {
    Status = pollingResponse.ContinuationToken is null ? "Completed" : "InProgress",
    pollingResponse.Text
  };
  // Completion is a one-time result: remove API state before returning the final response.
  if (pollingResponse.ContinuationToken is null && responses.TryRemove(id, out _))
  {
    Log.Information("[REMOVED] Completed response state released");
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
