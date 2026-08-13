using System.ClientModel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using OpenAI;
using ResiliencyMiddleware;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton<UsageAccountingState>();

// A REAL OpenAI client on purpose: actual token usage counted by the provider's tokenizer
// is the measured quantity here. A fake provider would derive usage from the same chars/4
// heuristic being evaluated, making the estimate-vs-actual comparison circular.
builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  string model = configuration["OpenAI:ModelId"]
    ?? throw new InvalidOperationException("OpenAI:ModelId configuration is missing.");
  string apiKey = configuration["OpenAI:ApiKey"]
    ?? throw new InvalidOperationException("OpenAI:ApiKey configuration is missing.");
  UsageAccountingState state = services.GetRequiredService<UsageAccountingState>();
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();

  return new OpenAIClient(apiKey)
    .GetChatClient(model)
    .AsIChatClient()
      .AsBuilder()
        .UseUsageAccounting(
          state,
          loggerFactory.CreateLogger("Cost.UsageAccounting"))
      .Build();
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();
int httpRequestCount = 0;

app.MapPost("/chat", async (
  [FromBody] ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  int httpRequestId = Interlocked.Increment(ref httpRequestCount);
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST #{HttpRequestId}] {Prompt}", httpRequestId, request.Message);

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync([new(ChatRole.User, request.Message)],
      cancellationToken: cancellationToken);
    Log.Information("[HTTP RESPONSE #{HttpRequestId}] [200 OK] [FINISH REASON: {FinishReason}] {Answer}",
      httpRequestId, response.FinishReason?.ToString().ToLowerInvariant(), response.Text);

    return Results.Ok(new
    {
      answer = response.Text,
      finish_reason = response.FinishReason,
      usage = new
      {
        input_tokens = response.Usage?.InputTokenCount,
        output_tokens = response.Usage?.OutputTokenCount,
        total_tokens = response.Usage?.TotalTokenCount
      }
    });
  }
  catch (ClientResultException exception)
  {
    int statusCode = exception.Status > 0
      ? exception.Status
      : StatusCodes.Status500InternalServerError;
    Log.Error(
      "[HTTP RESPONSE #{HttpRequestId}] [{StatusCode}] Provider failed — {Message}",
      httpRequestId,
      $"{statusCode} {ReasonPhrases.GetReasonPhrase(statusCode)}",
      exception.Message);

    return Results.Problem(
      title: "The AI provider call failed.",
      detail: exception.Message,
      statusCode: statusCode);
  }
})
  .WithName("Chat")
  .WithSummary("Send a prompt and account the actual token usage against the local estimate.");

app.MapGet("/usage", (UsageAccountingState state) =>
    Results.Ok(state.GetSnapshot()))
  .WithName("Usage")
  .WithSummary("Running totals: estimated vs. actual tokens and the cumulative estimate error.");

Log.Information("[CHAT CLIENT: OpenAI]");

app.Run();
