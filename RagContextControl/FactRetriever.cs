using System.Collections.Concurrent;
using System.Numerics.Tensors;
using Microsoft.Extensions.AI;

namespace RagContextControl;

public sealed class FactRetriever(
  IEmbeddingGenerator<string, 
  Embedding<float>> embeddingGenerator,
  RagOptions options)
{
  private readonly ConcurrentDictionary<string, IndexedFact> _indexedFacts =
    new(StringComparer.Ordinal);

  private readonly ConcurrentDictionary<string, byte> _ingestingIds =
    new(StringComparer.Ordinal);

  public int TotalFactCount => _indexedFacts.Count;

  public async Task<bool> IngestAsync(
    Fact fact,
    CancellationToken cancellationToken)
  {
    // Reserve the ID before embedding so concurrent duplicates do not incur provider cost.
    if (!_ingestingIds.TryAdd(fact.Id, 0))
    {
      return false;
    }

    try
    {
      if (_indexedFacts.ContainsKey(fact.Id))
      {
        return false;
      }

      Embedding<float> embedding = await embeddingGenerator.GenerateAsync(
        fact.Text,
        cancellationToken: cancellationToken);

      return _indexedFacts.TryAdd(fact.Id, new IndexedFact(fact, embedding.Vector));
    }
    finally
    {
      _ingestingIds.TryRemove(fact.Id, out _);
    }
  }

  public async Task<IReadOnlyList<RetrievedFact>> RetrieveAsync(
    string query,
    CancellationToken cancellationToken)
  {
    if (_indexedFacts.IsEmpty)
    {
      return [];
    }

    Embedding<float> queryEmbedding = await embeddingGenerator.GenerateAsync(
      query,
      cancellationToken: cancellationToken);

    return [.. _indexedFacts.Values
      .Select(fact => new RetrievedFact(
        fact.Fact.Id,
        fact.Fact.Text,
        TensorPrimitives.CosineSimilarity(queryEmbedding.Vector.Span, fact.Vector.Span)))
      .Where(result => result.Score >= options.MinimumSimilarity)
      .OrderByDescending(result => result.Score)
      .ThenBy(result => result.Id, StringComparer.Ordinal)
      .Take(options.TopK)];
  }
}
