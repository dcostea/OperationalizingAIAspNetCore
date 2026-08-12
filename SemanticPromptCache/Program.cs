using System.ClientModel;
using FakeChatClientTool;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;
using OpenAI;
using ResiliencyMiddleware;
using Scalar.AspNetCore;
using SemanticPromptCache;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClientOptions section is missing.");

  return new FakeChatClient(options);
});

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  return configuration.GetSection("SemanticCacheOptions").Get<SemanticCacheOptions>() ?? new SemanticCacheOptions();
});

// Real OpenAI embeddings make semantic similarity observable and repeatable. Exact hits never
// reach this generator; only new prompt text incurs embedding work.
builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  string embeddingModel = configuration["OpenAI:EmbeddingModelId"]
    ?? throw new InvalidOperationException("OpenAI:EmbeddingModelId configuration is missing.");
  string apiKey = configuration["OpenAI:ApiKey"]
    ?? throw new InvalidOperationException("OpenAI:ApiKey configuration is missing.");

  return new OpenAIClient(apiKey)
    .GetEmbeddingClient(embeddingModel)
    .AsIEmbeddingGenerator();
});

// The earlier RateLimiting lesson bounded incoming HTTP requests. This lesson isolates a
// different concern: avoiding repeated provider work after a request reaches the endpoint.
// The fake provider echoes the prompt and counts calls. A semantic hit returns the ORIGINAL
// prompt's answer, while /stats proves that exact and semantic hits avoided another chat call.
// The hybrid cache checks exact matches before generating embeddings for semantic comparison.
builder.Services.AddDistributedMemoryCache();
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  SemanticCacheOptions options = services.GetRequiredService<SemanticCacheOptions>();
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();

  return innerChatClient
    .AsBuilder()
      .UseHybridPromptCache(
        options.SimilarityThreshold,
        options.CacheDuration,
        loggerFactory.CreateLogger("Cost.HybridPromptCache"))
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

    string cacheKind = response.AdditionalProperties?["cacheKind"] as string ?? "unknown";
    double similarity = response.AdditionalProperties?["similarity"] is double value ? value : 0;

    Log.Information("[HTTP RESPONSE #{HttpRequestId}] [200 OK] [CACHE: {CacheKind}, SIMILARITY: {Similarity:0.000}] {Answer}",
      httpRequestId, cacheKind, similarity, response.Text);

    return Results.Ok(new
    {
      answer = response.Text,
      cache_kind = cacheKind,
      similarity
    });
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
  .WithSummary("Send a prompt through exact lookup first, then semantic lookup for paraphrases.");

app.MapGet("/stats", (FakeChatClient fakeChatClient) =>
    Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithSummary("Compare HTTP requests with provider calls to observe exact and semantic cache hits.");

app.Run();
