using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace CostControlMiddleware;

/// <summary>
/// Provides extension methods for adding a semantic response cache to a chat client builder.
/// </summary>
public static class SemanticResponseCacheExtensions
{
  /// <summary>
  /// Reuses completed answers by exact prompt, then by embedding similarity.
  /// Every exact miss generates an embedding; a threshold match is not proof of answer equivalence.
  /// Assumes one user text message and fixed chat options.
  /// </summary>
  public static ChatClientBuilder UseSemanticResponseCache(
    this ChatClientBuilder builder,
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    SemanticCache cache,
    double similarityThreshold,
    ILogger? logger = null)
  {
    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        List<ChatMessage> messageList = [.. messages];
        string prompt = messageList[0].Text;

        if (cache.FindExact(prompt) is SemanticCacheEntry exactMatch)
        {
          logger?.LogInformation("[SEMANTIC RESPONSE CACHE] EXACT HIT — embedding and chat skipped.");

          return new(new ChatMessage(ChatRole.Assistant, exactMatch.Answer))
          {
            FinishReason = ChatFinishReason.Stop
          };
        }

        logger?.LogInformation("[SEMANTIC RESPONSE CACHE] EXACT MISS — generating embedding.");
        Embedding<float> embedding = await embeddingGenerator.GenerateAsync(prompt, cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        (SemanticCacheEntry Entry, double Similarity)? bestMatch = cache.FindBestMatch(embedding.Vector.Span);

        if (bestMatch is { } match && match.Similarity >= similarityThreshold)
        {
          logger?.LogInformation(
            "[SEMANTIC RESPONSE CACHE] THRESHOLD MATCH — similarity {Similarity:0.000} >= {Threshold:0.000}; chat skipped.",
            match.Similarity, similarityThreshold);

          return new(new ChatMessage(ChatRole.Assistant, match.Entry.Answer))
          {
            FinishReason = ChatFinishReason.Stop
          };
        }

        logger?.LogInformation(
          "[SEMANTIC RESPONSE CACHE] SEMANTIC MISS — best {Similarity}, threshold {Threshold:0.000}; calling chat client.",
          bestMatch?.Similarity.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) ?? "none", similarityThreshold);

        ChatResponse response = await innerClient.GetResponseAsync(messageList, options, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (response.FinishReason == ChatFinishReason.Stop && !string.IsNullOrWhiteSpace(response.Text))
        {
          cache.Add(prompt, embedding, response.Text);
          logger?.LogInformation("[SEMANTIC RESPONSE CACHE] ITEM CACHED — expires in {CacheDuration}.", cache.CacheDuration);
        }

        return response;
      },
      getStreamingResponseFunc: null);
  }
}
