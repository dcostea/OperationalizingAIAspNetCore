using FakeChatClientKit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;
using System.ClientModel;
using ResiliencyWebApi;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClientOptions section is missing.");
  return options;
});

builder.Services.AddChatClient(services =>
{
  FakeChatClientOptions options = services.GetRequiredService<FakeChatClientOptions>();
  FakeChatClient client = new(options);
  return client;
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();
int httpRequestCount = 0;

app.MapPost("/chat", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  int httpRequestId = Interlocked.Increment(ref httpRequestCount);
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST #{HttpRequestId}] Prompt: {Prompt}", httpRequestId, request.Message);

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync([new(ChatRole.User, request.Message)],
      cancellationToken: cancellationToken);
    Log.Information("[HTTP RESPONSE #{HttpRequestId}] [200 OK] [FINISH REASON: {FinishReason}] Chat response: {Answer}",
      httpRequestId, response.FinishReason?.ToString().ToLowerInvariant(), response.Text);

    return Results.Ok(new { answer = response.Text, finish_reason = response.FinishReason });
  }
  catch (ClientResultException exception)
  {
    int statusCode = exception.Status > 0
      ? exception.Status
      : StatusCodes.Status500InternalServerError;
    Log.Error(
      "[HTTP RESPONSE #{HttpRequestId}] [{StatusCode}] Failed — {Message}",
      httpRequestId,
      $"{statusCode} {ReasonPhrases.GetReasonPhrase(statusCode)}",
      exception.Message);

    return Results.Problem(
      title: "The request failed - no resilience strategies are configured.",
      detail: exception.Message,
      statusCode: statusCode);
  }
})
  .WithName("Chat")
  .WithSummary("Send a prompt to the unprotected IChatClient.");

Log.Information("[STARTUP] Primary provider scenario: {Scenario}", app.Services.GetRequiredService<FakeChatClientOptions>().Scenario);

app.Run();
