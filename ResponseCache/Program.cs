using System.ClientModel;
using FakeChatClientTool;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Memory;
using CostControlMiddleware;
using ResponseCache;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>()!;

  return new FakeChatClient(options);
});

builder.Services.AddMemoryCache();

builder.Services.AddChatClient(services =>
{
  FakeChatClient chatClient = services.GetRequiredService<FakeChatClient>();

  IMemoryCache cache = services.GetRequiredService<IMemoryCache>();
  CacheOptions options = services.GetRequiredService<IConfiguration>()
    .GetSection("CacheOptions").Get<CacheOptions>()!;

  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();

  return chatClient.AsBuilder()
    .UseExactResponseCache(cache, options.CacheDuration, loggerFactory.CreateLogger("Cost.ResponseCache"))
    .Build(services);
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

    Log.Information("[HTTP RESPONSE #{HttpRequestId}] [200 OK] {Answer}",
      httpRequestId, response.Text);

    return Results.Ok(new { answer = response.Text });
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
      title: "The chat call failed.",
      detail: exception.Message,
      statusCode: statusCode);
  }
})
  .WithName("Chat")
  .WithSummary("Reuse a cached answer for an identical prompt.")
  .WithDescription("Repeat a prompt and inspect the MISS, ITEM CACHED, and HIT console logs.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

Log.Information("[CHAT CLIENT: FakeChatClient]");

app.Run();

