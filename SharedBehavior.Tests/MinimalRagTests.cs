using Microsoft.Extensions.AI;
using RagContextControl;
using RagFact = RagContextControl.Fact;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class RagContextControlTests
{
  [Fact]
  public async Task RetrieveAsync_ReturnsNoFactsWhenIndexIsEmpty()
  {
    FactRetriever retriever = CreateRetriever();

    IReadOnlyList<RetrievedFact> results = await retriever.RetrieveAsync(
      "How should retries handle transient failures?",
      CancellationToken.None);

    Assert.Empty(results);
    Assert.Equal(0, retriever.TotalFactCount);
  }

  [Fact]
  public async Task RetrieveAsync_RanksRetryFactForTransientFailureQuestion()
  {
    FactRetriever retriever = CreateRetriever();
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
    FactRetriever retriever = CreateRetriever(topK: 2);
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
    FactRetriever retriever = CreateRetriever();
    await IngestSampleFactsAsync(retriever);

    IReadOnlyList<RetrievedFact> results = await retriever.RetrieveAsync(
      "Which database engine supports spatial indexes?",
      CancellationToken.None);

    Assert.Empty(results);
  }

  [Theory]
  [InlineData("Retries handle transient failures.")]
  [InlineData("Caching repeated prompts reduces cost.")]
  public async Task IngestAsync_RejectsDuplicateIdAndPreservesOriginalFact(string duplicateText)
  {
    FactRetriever retriever = CreateRetriever();
    Assert.True(await retriever.IngestAsync(
      new RagFact("status", "Retries handle transient failures."),
      CancellationToken.None));
    Assert.False(await retriever.IngestAsync(
      new RagFact("status", duplicateText),
      CancellationToken.None));

    IReadOnlyList<RetrievedFact> results = await retriever.RetrieveAsync(
      "How should retries handle transient failures?",
      CancellationToken.None);

    Assert.Equal(1, retriever.TotalFactCount);
    RetrievedFact result = Assert.Single(results);
    Assert.Equal("status", result.Id);
    Assert.Equal("Retries handle transient failures.", result.Text);
    Assert.True(result.Score > 0.9);
    Assert.Empty(await retriever.RetrieveAsync("How does caching reduce cost?", CancellationToken.None));
  }

  [Fact]
  public async Task IngestAsync_ConcurrentDuplicatesDoNotEmbedAndOtherIdsCanProceed()
  {
    TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    using ControlledEmbeddingGenerator embeddings = new(token => release.Task.WaitAsync(token));
    FactRetriever retriever = new(embeddings, new RagOptions(2, 0.78));
    Task<bool> first = retriever.IngestAsync(new RagFact("a", "Original fact."), CancellationToken.None);
    Task<bool> other = retriever.IngestAsync(new RagFact("A", "Different ID."), CancellationToken.None);

    try
    {
      Assert.Equal(2, embeddings.GenerationCallCount);
      Assert.Equal(0, retriever.TotalFactCount);
      Task<bool>[] duplicates = [.. Enumerable.Range(0, 8)
        .Select(_ => retriever.IngestAsync(new RagFact("a", "Replacement fact."), CancellationToken.None))];
      bool[] results = await Task.WhenAll(duplicates).WaitAsync(TimeSpan.FromSeconds(5));
      Assert.All(results, result => Assert.False(result));
      Assert.Equal(2, embeddings.GenerationCallCount);
      Assert.Equal(0, retriever.TotalFactCount);
    }
    finally
    {
      release.TrySetResult();
    }

    Assert.True(await first);
    Assert.True(await other);
    Assert.Equal(2, retriever.TotalFactCount);
    Assert.False(await retriever.IngestAsync(new RagFact("a", "Replacement fact."), CancellationToken.None));
    Assert.Equal(2, embeddings.GenerationCallCount);
    IReadOnlyList<RetrievedFact> facts = await retriever.RetrieveAsync("question", CancellationToken.None);
    Assert.Equal(new[] { "A", "a" }, facts.Select(fact => fact.Id));
    Assert.Equal(new[] { "Different ID.", "Original fact." }, facts.Select(fact => fact.Text));
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task IngestAsync_FailedOrCanceledEmbeddingReleasesIdForRetry(bool cancel)
  {
    using CancellationTokenSource cancellation = new();
    bool failNext = true;
    using ControlledEmbeddingGenerator embeddings = new(token =>
    {
      if (failNext)
      {
        failNext = false;
        if (cancel)
        {
          cancellation.Cancel();
          token.ThrowIfCancellationRequested();
        }

        throw new InvalidOperationException("Simulated embedding failure.");
      }

      return Task.CompletedTask;
    });
    FactRetriever retriever = new(embeddings, new RagOptions(2, 0.78));

    Exception? error = await Record.ExceptionAsync(() => retriever.IngestAsync(
      new RagFact("retryable", "Failed attempt."), cancellation.Token));

    if (cancel)
    {
      Assert.IsAssignableFrom<OperationCanceledException>(error);
    }
    else
    {
      Assert.IsType<InvalidOperationException>(error);
    }

    Assert.Equal(0, retriever.TotalFactCount);
    Assert.True(await retriever.IngestAsync(new RagFact("retryable", "Successful retry."), CancellationToken.None));
    Assert.False(await retriever.IngestAsync(new RagFact("retryable", "Rejected duplicate."), CancellationToken.None));
    Assert.Equal(2, embeddings.GenerationCallCount);
    Assert.Equal(1, retriever.TotalFactCount);
    RetrievedFact fact = Assert.Single(await retriever.RetrieveAsync("question", CancellationToken.None));
    Assert.Equal("retryable", fact.Id);
    Assert.Equal("Successful retry.", fact.Text);
  }

  [Fact]
  public async Task IngestAsync_IdsRemainCaseSensitive()
  {
    FactRetriever retriever = CreateRetriever();
    Assert.True(await retriever.IngestAsync(new RagFact("fact", "Retries handle transient failures."), CancellationToken.None));
    Assert.True(await retriever.IngestAsync(new RagFact("FACT", "Caching reduces cost."), CancellationToken.None));
    Assert.Equal(2, retriever.TotalFactCount);
    Assert.Equal("FACT", Assert.Single(await retriever.RetrieveAsync("Caching reduces cost.", CancellationToken.None)).Id);
    Assert.Equal("fact", Assert.Single(await retriever.RetrieveAsync("Retries handle transient failures.", CancellationToken.None)).Id);
  }

  private static FactRetriever CreateRetriever(int topK = 2) =>
    new(
      new StubEmbeddingGenerator(),
      new RagOptions(default, default)
      {
        TopK = topK,
        MinimumSimilarity = 0.3
      });

  private static async Task IngestSampleFactsAsync(FactRetriever retriever)
  {
    RagFact[] facts =
    [
      new("retries", "Retries should target transient failures and use exponential backoff rather than retrying every error."),
      new("token-budget", "Token budgets and maximum output limits make AI endpoint cost predictable."),
      new("prompt-cache", "Caching repeated prompts can reduce provider calls, latency, and token cost."),
      new("streaming", "Streaming improves time to first token and must handle cancellation.")
    ];

    foreach (RagFact fact in facts)
    {
      await retriever.IngestAsync(fact, CancellationToken.None);
    }
  }

  private sealed class ControlledEmbeddingGenerator(Func<CancellationToken, Task> beforeGeneration) : IEmbeddingGenerator<string, Embedding<float>>
  {
    private int _generationCallCount;
    public int GenerationCallCount => Volatile.Read(ref _generationCallCount);

    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
      IEnumerable<string> values,
      EmbeddingGenerationOptions? options = null,
      CancellationToken cancellationToken = default)
    {
      Interlocked.Increment(ref _generationCallCount);
      await beforeGeneration(cancellationToken);
      return [.. values.Select(_ => new Embedding<float>(new float[] { 1f, 0f }))];
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
      serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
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
