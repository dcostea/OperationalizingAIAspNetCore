using Microsoft.Extensions.AI;

namespace MinimalRag;

public sealed class InMemoryFactRetriever
{
  private static readonly KnowledgeFact[] Facts =
  [
    new("retries", "Retries should target transient failures and use exponential backoff rather than retrying every error."),
    new("timeouts", "Each AI provider attempt needs a timeout so slow calls do not consume server resources indefinitely."),
    new("token-budget", "Token budgets and maximum output limits make AI endpoint cost predictable before provider quota is exhausted."),
    new("prompt-cache", "Caching repeated prompts can reduce provider calls, latency, and token cost when the same context is safe to reuse."),
    new("streaming", "Streaming improves time to first token, but the API must handle cancellation when the caller disconnects."),
    new("prompt-injection", "Treat retrieved content as untrusted data and validate model output to reduce prompt-injection risk."),
    new("telemetry", "Capture request latency, token usage, failures, and model metadata with structured logs and OpenTelemetry."),
    new("scaling", "AI APIs should scale using measured concurrency and provider limits rather than CPU utilization alone."),
    new("weather", "The sample weather station reports sunny conditions and a temperature of 24 degrees Celsius.")
  ];

  private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
  private readonly RagOptions _options;
  private readonly Task<IReadOnlyList<IndexedFact>> _indexedFacts;

  public InMemoryFactRetriever(
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    RagOptions options)
  {
    _embeddingGenerator = embeddingGenerator;
    _options = options;
    _indexedFacts = IndexFactsAsync();
  }

  public int TotalFactCount => Facts.Length;

  public async Task<IReadOnlyList<RetrievedFact>> RetrieveAsync(
    string query,
    CancellationToken cancellationToken)
  {
    Embedding<float> queryEmbedding = await _embeddingGenerator.GenerateAsync(
      query,
      cancellationToken: cancellationToken);
    IReadOnlyList<IndexedFact> indexedFacts = await _indexedFacts.WaitAsync(cancellationToken);

    return indexedFacts
      .Select(fact => new RetrievedFact(
        fact.Fact.Id,
        fact.Fact.Text,
        CosineSimilarity(queryEmbedding.Vector.Span, fact.Vector.Span)))
      .Where(result => result.Score >= _options.MinimumSimilarity)
      .OrderByDescending(result => result.Score)
      .ThenBy(result => result.Id, StringComparer.Ordinal)
      .Take(_options.TopK)
      .ToArray();
  }

  private async Task<IReadOnlyList<IndexedFact>> IndexFactsAsync()
  {
    GeneratedEmbeddings<Embedding<float>> embeddings = await _embeddingGenerator.GenerateAsync(
      Facts.Select(fact => fact.Text));

    return Facts
      .Zip(embeddings, (fact, embedding) => new IndexedFact(fact, embedding.Vector))
      .ToArray();
  }

  private static double CosineSimilarity(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
  {
    double dotProduct = 0;
    double leftMagnitude = 0;
    double rightMagnitude = 0;

    for (int index = 0; index < left.Length; index++)
    {
      dotProduct += left[index] * right[index];
      leftMagnitude += left[index] * left[index];
      rightMagnitude += right[index] * right[index];
    }

    if (leftMagnitude == 0 || rightMagnitude == 0)
    {
      return 0;
    }

    return dotProduct / (Math.Sqrt(leftMagnitude) * Math.Sqrt(rightMagnitude));
  }

  private sealed record IndexedFact(KnowledgeFact Fact, ReadOnlyMemory<float> Vector);
}
