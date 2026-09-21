using System.ClientModel;
using CostControlMiddleware;
using FakeChatClientTool;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using SemanticResponseCache;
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

// Real OpenAI embeddings make semantic similarity observable, but scores are model-dependent.
// Exact hits skip this generator; every exact miss performs embedding work.
builder.Services.AddEmbeddingGenerator(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  string embeddingModel = configuration["OpenAI:EmbeddingModelId"]!;
  string apiKey = configuration["OpenAI:ApiKey"]!;

  return new OpenAIClient(apiKey)
    .GetEmbeddingClient(embeddingModel)
    .AsIEmbeddingGenerator();
});

builder.Services.AddSingleton(services =>
{
  SemanticCacheOptions options = services.GetRequiredService<IConfiguration>()
    .GetSection("SemanticCacheOptions").Get<SemanticCacheOptions>()!;
  return new SemanticCache(options.CacheDuration);
});

builder.Services.AddChatClient(services =>
{
  FakeChatClient chatClient = services.GetRequiredService<FakeChatClient>();
  IEmbeddingGenerator<string, Embedding<float>> embeddings =
    services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();

  SemanticCacheOptions options = services.GetRequiredService<IConfiguration>()
    .GetSection("SemanticCacheOptions").Get<SemanticCacheOptions>()!;
  SemanticCache cache = services.GetRequiredService<SemanticCache>();

  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();

  return chatClient.AsBuilder()
    .UseSemanticResponseCache(embeddings, cache, options.SimilarityThreshold,
      loggerFactory.CreateLogger("Cost.SemanticResponseCache"))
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
      "[HTTP RESPONSE #{HttpRequestId}] [{StatusCode}] FAILED — {Message}",
      httpRequestId,
      $"{statusCode} {ReasonPhrases.GetReasonPhrase(statusCode)}",
      exception.Message);

    return Results.Problem(
      title: "The embedding or chat call failed.",
      detail: exception.Message,
      statusCode: statusCode);
  }
})
  .WithName("Chat")
  .WithDescription("Repeat identical text for EXACT HIT; paraphrase for a possible THRESHOLD MATCH. Exact misses use real OpenAI embeddings; chat is fake. Similarity does not prove answer equivalence.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

Log.Information("[CHAT CLIENT: FakeChatClient]");

app.Run();

