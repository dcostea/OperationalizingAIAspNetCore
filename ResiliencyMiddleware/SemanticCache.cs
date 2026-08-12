using System.Numerics.Tensors;
using Microsoft.Extensions.AI;

namespace ResiliencyMiddleware;

internal sealed class SemanticCache(TimeSpan cacheDuration)
{
  private readonly List<SemanticCacheEntry> _entries = [];
  private readonly Lock _lock = new();

  public void Add(string prompt, Embedding<float> embedding, ChatResponse response)
  {
    lock (_lock)
    {
      _entries.Add(new SemanticCacheEntry(
        prompt,
        embedding,
        response,
        DateTimeOffset.UtcNow.Add(cacheDuration)));
    }
  }

  public SemanticCacheEntry? FindExact(string prompt)
  {
    lock (_lock)
    {
      RemoveExpiredEntries();
      return _entries.LastOrDefault(entry =>
        string.Equals(entry.Prompt, prompt, StringComparison.Ordinal));
    }
  }

  public (SemanticCacheEntry Entry, double Similarity)? FindBestMatch(
    string prompt,
    ReadOnlySpan<float> promptVector)
  {
    lock (_lock)
    {
      RemoveExpiredEntries();

      SemanticCacheEntry? bestEntry = null;
      double bestSimilarity = double.MinValue;

      foreach (SemanticCacheEntry entry in _entries)
      {
        if (!SemanticCachePromptCompatibility.HaveMatchingAnchors(prompt, entry.Prompt))
        {
          continue;
        }

        double similarity = TensorPrimitives.CosineSimilarity(promptVector, entry.Embedding.Vector.Span);
        if (similarity > bestSimilarity)
        {
          bestSimilarity = similarity;
          bestEntry = entry;
        }
      }

      return bestEntry is null ? null : (bestEntry, bestSimilarity);
    }
  }

  private void RemoveExpiredEntries() =>
    _entries.RemoveAll(entry => entry.ExpiresAt <= DateTimeOffset.UtcNow);
}
