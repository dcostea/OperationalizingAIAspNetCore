using Microsoft.Extensions.AI;
using RagContextControl;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class RagContextControlTests
{
  [Fact]
  public async Task RetrieveAsync_ReturnsNoFactsWhenIndexIsEmpty()
  {
    InMemoryFactRetriever retriever = CreateRetriever();

    IReadOnlyList<RetrievedFact> results = await retriever.RetrieveAsync(
      "How should retries handle transient failures?",
      CancellationToken.None);

    Assert.Empty(results);
    Assert.Equal(0, retriever.TotalFactCount);
  }

  [Fact]
  public async Task RetrieveAsync_RanksRetryFactForTransientFailureQuestion()
  {
    InMemoryFactRetriever retriever = CreateRetriever();
    await IngestSampleFactsAsync(retriever);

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
    await IngestSampleFactsAsync(retriever);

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
    await IngestSampleFactsAsync(retriever);

    IReadOnlyList<RetrievedFact> results = await retriever.RetrieveAsync(
      "Which database engine supports spatial indexes?",
      CancellationToken.None);

    Assert.Empty(results);
  }

  [Fact]
  public async Task IngestAsync_ReplacesFactWithSameId()
  {
    InMemoryFactRetriever retriever = CreateRetriever();
    await retriever.IngestAsync(
      new KnowledgeFact("status", "Retries handle transient failures."),
      CancellationToken.None);
    await retriever.IngestAsync(
      new KnowledgeFact("status", "Caching repeated prompts reduces cost."),
      CancellationToken.None);

    IReadOnlyList<RetrievedFact> results = await retriever.RetrieveAsync(
      "How does caching reduce cost?",
      CancellationToken.None);

    Assert.Equal(1, retriever.TotalFactCount);
    RetrievedFact result = Assert.Single(results);
    Assert.Equal("Caching repeated prompts reduces cost.", result.Text);
  }

  private static InMemoryFactRetriever CreateRetriever(int topK = 2) =>
    new(
      new StubEmbeddingGenerator(),
      new RagOptions
      {
        TopK = topK,
        MinimumSimilarity = 0.3
      });

  private static async Task IngestSampleFactsAsync(InMemoryFactRetriever retriever)
  {
    KnowledgeFact[] facts =
    [
      new("retries", "Retries should target transient failures and use exponential backoff rather than retrying every error."),
      new("token-budget", "Token budgets and maximum output limits make AI endpoint cost predictable."),
      new("prompt-cache", "Caching repeated prompts can reduce provider calls, latency, and token cost."),
      new("streaming", "Streaming improves time to first token and must handle cancellation.")
    ];

    foreach (KnowledgeFact fact in facts)
    {
      await retriever.IngestAsync(fact, CancellationToken.None);
    }
  }

  // Deterministic keyword-projection stub so retriever mechanics (threshold
  // filtering, Top-K bounding, ordering) can be tested offline without a
  // real embedding provider.
  private sealed class StubEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
  {
    private static readonly string[][] KeywordDimensions =
    [
      ["retry", "retries", "transient", "failure", "failures"],
      ["budget", "budgets", "cost"],
      ["cache", "caching", "reuse"],
      ["timeout", "latency"]
    ];

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
      IEnumerable<string> values,
      EmbeddingGenerationOptions? options = null,
      CancellationToken cancellationToken = default)
    {
      GeneratedEmbeddings<Embedding<float>> embeddings =
      [
        .. values.Select(value => new Embedding<float>(CreateVector(value)))
      ];

      return Task.FromResult(embeddings);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
      serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }

    private static float[] CreateVector(string value)
    {
      HashSet<string> words = value
        .ToLowerInvariant()
        .Split([' ', ',', '.', '!', '?'], StringSplitOptions.RemoveEmptyEntries)
        .ToHashSet(StringComparer.Ordinal);

      float[] vector = new float[KeywordDimensions.Length];
      for (int dimension = 0; dimension < KeywordDimensions.Length; dimension++)
      {
        vector[dimension] = KeywordDimensions[dimension].Count(words.Contains);
      }

      return vector;
    }
  }
}
