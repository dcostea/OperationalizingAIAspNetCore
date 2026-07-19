using Microsoft.Extensions.AI;
using MinimalRag;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class MinimalRagTests
{
  [Fact]
  public async Task EmbeddingGenerator_ReturnsDeterministicVectors()
  {
    InMemoryEmbeddingGenerator generator = new();

    Embedding<float> first = await generator.GenerateAsync("retry transient failure");
    Embedding<float> second = await generator.GenerateAsync("retry transient failure");

    Assert.Equal(first.Vector.ToArray(), second.Vector.ToArray());
  }

  [Fact]
  public async Task RetrieveAsync_RanksRetryFactForTransientFailureQuestion()
  {
    InMemoryFactRetriever retriever = CreateRetriever();

    IReadOnlyList<RetrievedFact> results = await retriever.RetrieveAsync(
      "How should retries handle transient failures?",
      CancellationToken.None);

    Assert.NotEmpty(results);
    RetrievedFact result = results[0];
    Assert.Equal("retries", result.Id);
    Assert.True(result.Score > 0.9);
  }

  [Fact]
  public async Task RetrieveAsync_RespectsTopKForMultiTopicQuestion()
  {
    InMemoryFactRetriever retriever = CreateRetriever(topK: 2);

    IReadOnlyList<RetrievedFact> results = await retriever.RetrieveAsync(
      "How do token budgets control cost and caching reuse prompts?",
      CancellationToken.None);

    Assert.Equal(2, results.Count);
    Assert.Contains(results, result => result.Id == "token-budget");
    Assert.Contains(results, result => result.Id == "prompt-cache");
  }

  [Fact]
  public async Task RetrieveAsync_FiltersUnrelatedQuestion()
  {
    InMemoryFactRetriever retriever = CreateRetriever();

    IReadOnlyList<RetrievedFact> results = await retriever.RetrieveAsync(
      "Which database engine supports spatial indexes?",
      CancellationToken.None);

    Assert.Empty(results);
  }

  private static InMemoryFactRetriever CreateRetriever(int topK = 2) =>
    new(
      new InMemoryEmbeddingGenerator(),
      new RagOptions
      {
        TopK = topK,
        MinimumSimilarity = 0.25
      });
}
