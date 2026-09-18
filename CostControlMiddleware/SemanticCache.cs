using System.Numerics.Tensors;
using Microsoft.Extensions.AI;

namespace CostControlMiddleware;

public sealed class SemanticCache(TimeSpan cacheDuration)
{
  private readonly List<SemanticCacheEntry> _entries = [];

  public TimeSpan CacheDuration => cacheDuration;

  internal void Add(string prompt, Embedding<float> embedding, string answer)
  {
    RemoveExpiredEntries();
    _entries.Add(new SemanticCacheEntry(
      prompt,
      embedding,
      answer,
      DateTimeOffset.UtcNow.Add(cacheDuration)));
  }

  internal SemanticCacheEntry? FindExact(string prompt)
  {
    RemoveExpiredEntries();
    return _entries.LastOrDefault(entry =>
      string.Equals(entry.Prompt, prompt, StringComparison.Ordinal));
  }

  internal (SemanticCacheEntry Entry, double Similarity)? FindBestMatch(
    ReadOnlySpan<float> promptEmbeddings)
  {
    RemoveExpiredEntries();

    SemanticCacheEntry? bestEntry = null;
    double bestSimilarity = double.MinValue;

    foreach (SemanticCacheEntry entry in _entries)
    {
      double similarity = TensorPrimitives.CosineSimilarity(promptEmbeddings, entry.Embedding.Vector.Span);
      if (similarity > bestSimilarity)
      {
        bestSimilarity = similarity;
        bestEntry = entry;
      }
    }

    return bestEntry is null ? null : (bestEntry, bestSimilarity);
  }

  private void RemoveExpiredEntries() =>
    _entries.RemoveAll(entry => entry.ExpiresAt <= DateTimeOffset.UtcNow);
}
