using System.Collections.Concurrent;
using BackgroundResponsePolling;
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
  return new FakeBackgroundPollingChatClient(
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
ConcurrentDictionary<string, BackgroundJob> jobs = new();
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
  logger.LogInformation("[HTTP REQUEST #{RequestId}] SUBMIT — {Provider}", requestId, selectedProvider);

  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.User, message)],
    new() { AllowBackgroundResponses = true },
    cancellationToken);

  string id = Guid.NewGuid().ToString("N");
  string statusUrl = $"/background/{id}";
  jobs[id] = new(requestId, selectedProvider, response.ContinuationToken, response.Text);
  logger.LogInformation("[BACKGROUND #{RequestId}] ACCEPTED — {Provider}; status URL {StatusUrl}",
    requestId, selectedProvider, statusUrl);

  return TypedResults.Accepted(statusUrl, new { id });
})
  .Produces(StatusCodes.Status202Accepted)
  .ProducesProblem(StatusCodes.Status400BadRequest)
  .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
  .WithSummary("Start a background response")
  .WithDescription("Returns 202 Accepted and a Location to poll. The provider continuation token stays in the API.");

app.MapGet("/background/{id}", async Task<IResult> (
  string id,
  HttpContext context,
  ILoggerFactory loggerFactory,
  CancellationToken cancellationToken) =>
{
  if (!jobs.TryGetValue(id, out BackgroundJob? job))
  {
    return TypedResults.NotFound();
  }

  ILogger logger = loggerFactory.CreateLogger("Background");
  if (job.ContinuationToken is not null)
  {
    IChatClient chatClient = context.RequestServices.GetRequiredKeyedService<IChatClient>(job.Provider);
    logger.LogInformation("[BACKGROUND #{RequestId}] POLL — {Provider}", job.RequestId, job.Provider);
    ChatResponse response = await chatClient.GetResponseAsync(
      [],
      new() { ContinuationToken = job.ContinuationToken },
      cancellationToken);

    jobs.TryUpdate(id, job with { ContinuationToken = response.ContinuationToken, Text = response.Text }, job);
    if (!jobs.TryGetValue(id, out job))
    {
      return TypedResults.StatusCode(StatusCodes.Status410Gone);
    }

    logger.LogInformation("[BACKGROUND #{RequestId}] {Status}", job.RequestId,
      job.ContinuationToken is null ? "COMPLETED — result ready" : "IN PROGRESS — continuation token retained");
  }
  var result = new
  {
    Status = job.ContinuationToken is null ? "Completed" : "InProgress",
    job.Text
  };
  if (job.ContinuationToken is null && jobs.TryRemove(id, out _))
  {
    logger.LogInformation("[BACKGROUND #{RequestId}] REMOVED — completed job state released", job.RequestId);
  }

  return TypedResults.Ok(result);
})
  .Produces(StatusCodes.Status200OK)
  .Produces(StatusCodes.Status404NotFound)
  .Produces(StatusCodes.Status410Gone)
  .WithSummary("Poll a background response")
  .WithDescription("HTTP 200 can mean InProgress. For Completed, the API releases job state before writing the final response; this is not a browser acknowledgement.");

app.Run();

namespace BackgroundResponsePolling
{
  public partial class Program;
}
