using FakeChatClientKit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using MinimalRag;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>, InMemoryEmbeddingGenerator>();
builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  return configuration.GetSection("RagOptions").Get<RagOptions>() ?? new RagOptions();
});
builder.Services.AddSingleton<InMemoryFactRetriever>();
builder.Services.AddSingleton<IChatClient>(new FakeChatClient(new FakeChatClientOptions()));

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  [FromBody] ChatRequest request,
  InMemoryFactRetriever retriever,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  IReadOnlyList<RetrievedFact> retrievedFacts = await retriever.RetrieveAsync(
    request.Message,
    cancellationToken);

  string retrievedContext = retrievedFacts.Count == 0
    ? "No relevant facts were retrieved."
    : string.Join(Environment.NewLine, retrievedFacts.Select(fact => $"- {fact.Text}"));

  string groundedPrompt = $$"""
    Answer the question using only the retrieved facts.
    If the facts do not contain the answer, say that the knowledge base does not contain it.

    Retrieved facts:
    {{retrievedContext}}

    Question:
    {{request.Message}}
    """;

  ChatResponse response = await chatClient.GetResponseAsync(
    [new ChatMessage(ChatRole.User, groundedPrompt)],
    cancellationToken: cancellationToken);

  Log.Information(
    "[RAG] Retrieved {RetrievedFactCount}/{TotalFactCount} facts and sent {ContextCharacters} context characters for {Question}",
    retrievedFacts.Count,
    retriever.TotalFactCount,
    retrievedContext.Length,
    request.Message);

  return Results.Ok(new
  {
    answer = response.Text,
    totalFactCount = retriever.TotalFactCount,
    retrievedFactCount = retrievedFacts.Count,
    retrievedContextCharacters = retrievedContext.Length,
    retrievedFacts = retrievedFacts.Select(fact => new
    {
      fact.Id,
      fact.Text,
      score = Math.Round(fact.Score, 3)
    }),
    providerPrompt = groundedPrompt
  });
})
  .WithName("GroundedChat")
  .WithSummary("Retrieve relevant in-memory facts and send only that context to the chat client.");

app.Run();

public partial class Program;
