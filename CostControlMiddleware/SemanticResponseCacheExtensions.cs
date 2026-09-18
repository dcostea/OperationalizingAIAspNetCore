using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace CostControlMiddleware;

/// <summary>
/// Provides extension methods for adding a semantic response cache to a chat client builder.
/// </summary>
public static class SemanticResponseCacheExtensions
{
  /// <summary>
  /// Adds a semantic response cache to the chat client builder. 
  /// The cache stores responses based on the semantic similarity of the prompts, 
  /// allowing for faster responses by avoiding repeated calls to the underlying provider for similar prompts.
  /// </summary>
  /// <param name="builder"></param>
  /// <param name="embeddingGenerator"></param>
  /// <param name="cache"></param>
  /// <param name="similarityThreshold"></param>
  /// <param name="logger"></param>
  /// <returns></returns>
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
          logger?.LogInformation("[SEMANTIC RESPONSE CACHE] EXACT HIT — embedding and provider calls skipped.");
          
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
            "[SEMANTIC RESPONSE CACHE] SEMANTIC HIT — similarity {Similarity:0.000} (threshold {Threshold:0.000}); provider call skipped.",
            match.Similarity, similarityThreshold);

          return new(new ChatMessage(ChatRole.Assistant, match.Entry.Answer))
          {
            FinishReason = ChatFinishReason.Stop
          };
        }

        logger?.LogInformation(
          "[SEMANTIC RESPONSE CACHE] SEMANTIC MISS — no answer at threshold {Threshold:0.000} (best similarity {Similarity:0.000}); calling provider.",
          similarityThreshold, bestMatch?.Similarity ?? 0);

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
