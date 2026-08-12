using System.Collections.Concurrent;
using Microsoft.Extensions.AI;

namespace RagContextControl;

public sealed class InMemoryFactRetriever
{
  private readonly ConcurrentDictionary<string, IndexedFact> _indexedFacts =
    new(StringComparer.Ordinal);
  private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
  private readonly RagOptions _options;

  public InMemoryFactRetriever(
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    RagOptions options)
  {
    _embeddingGenerator = embeddingGenerator;
    _options = options;
  }

  public int TotalFactCount => _indexedFacts.Count;

  public async Task IngestAsync(
    KnowledgeFact fact,
    CancellationToken cancellationToken)
  {
    Embedding<float> embedding = await _embeddingGenerator.GenerateAsync(
      fact.Text,
      cancellationToken: cancellationToken);

    _indexedFacts[fact.Id] = new IndexedFact(fact, embedding.Vector);
  }

  public async Task<IReadOnlyList<RetrievedFact>> RetrieveAsync(
    string query,
    CancellationToken cancellationToken)
  {
    if (_indexedFacts.IsEmpty)
    {
      return [];
    }

    Embedding<float> queryEmbedding = await _embeddingGenerator.GenerateAsync(
      query,
      cancellationToken: cancellationToken);

    return _indexedFacts.Values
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

  private static double CosineSimilarity(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
  {
    if (left.Length != right.Length)
    {
      throw new InvalidOperationException(
        $"Embedding dimensions must match. Query has {left.Length}; fact has {right.Length}.");
    }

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
