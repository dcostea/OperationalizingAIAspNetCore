using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace ResiliencyMiddleware;

public static class PromptCostControlExtensions
{
  public static ChatClientBuilder UseOutputLimit(
    this ChatClientBuilder builder,
    int maxOutputTokens,
    ILogger? logger = null)
  {
    return builder.Use(
      getResponseFunc: (messages, options, innerClient, cancellationToken) =>
      {
        ChatOptions effectiveOptions = options?.Clone() ?? new ChatOptions();
        effectiveOptions.MaxOutputTokens = maxOutputTokens;
        logger?.LogInformation("[OUTPUT LIMIT] Maximum output tokens: {MaxOutputTokens}", maxOutputTokens);
        return innerClient.GetResponseAsync(messages, effectiveOptions, cancellationToken);
      },
      getStreamingResponseFunc: null);
  }

  /// <summary>
  /// Caches successful complete responses by exact message content. Unlike
  /// <see cref="SemanticCacheExtensions.UseHybridPromptCache"/>, this cache does not generate
  /// embeddings or match paraphrases.
  /// </summary>
  public static ChatClientBuilder UseExactPromptCache(
    this ChatClientBuilder builder,
    TimeSpan cacheDuration,
    ILogger? logger = null)
  {
    ConcurrentDictionary<string, CacheEntry> cache = new();

    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        List<ChatMessage> messageList = messages.ToList();

        if (options is not null)
        {
          return await innerClient.GetResponseAsync(messageList, options, cancellationToken);
        }

        string key = string.Join("\n", messageList.Select(message => $"{message.Role}:{message.Text}"));

        if (cache.TryGetValue(key, out CacheEntry? entry) && entry.ExpiresAt > DateTimeOffset.UtcNow)
        {
          logger?.LogInformation("[EXACT PROMPT CACHE] HIT");
          return entry.Response;
        }

        logger?.LogInformation("[EXACT PROMPT CACHE] MISS");
        ChatResponse response = await innerClient.GetResponseAsync(messageList, options, cancellationToken);

        if (response.FinishReason == ChatFinishReason.Stop)
        {
          cache[key] = new CacheEntry(response, DateTimeOffset.UtcNow.Add(cacheDuration));
        }

        return response;
      },
      getStreamingResponseFunc: null);
  }

  private sealed record CacheEntry(ChatResponse Response, DateTimeOffset ExpiresAt);
}
