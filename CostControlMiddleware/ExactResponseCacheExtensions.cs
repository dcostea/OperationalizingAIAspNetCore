using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace CostControlMiddleware;

/// <summary>
/// Provides extension methods for adding an exact response cache to a chat client builder.
/// </summary>
public static class ExactResponseCacheExtensions
{
  /// <summary>
  /// Caches completed answer text by exact prompt, with absolute expiry.
  /// Assumes one user text message and fixed chat options.
  /// </summary>
  public static ChatClientBuilder UseExactResponseCache(
    this ChatClientBuilder builder,
    IMemoryCache cache,
    TimeSpan cacheDuration,
    ILogger? logger = null)
  {
    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        List<ChatMessage> messageList = [.. messages];
        string prompt = messageList[0].Text;

        if (cache.TryGetValue(prompt, out string? cachedAnswer))
        {
          logger?.LogInformation("[RESPONSE CACHE] HIT — chat skipped.");
          return new ChatResponse(new ChatMessage(ChatRole.Assistant, cachedAnswer))
          {
            FinishReason = ChatFinishReason.Stop
          };
        }

        logger?.LogInformation("[RESPONSE CACHE] MISS — calling chat client.");

        ChatResponse response = await innerClient.GetResponseAsync(messageList, options, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (response.FinishReason == ChatFinishReason.Stop && !string.IsNullOrWhiteSpace(response.Text))
        {
          cache.Set(prompt, response.Text, cacheDuration);
          logger?.LogInformation("[RESPONSE CACHE] ITEM CACHED — expires in {CacheDuration}.", cacheDuration);
        }

        return response;
      },
      getStreamingResponseFunc: null);
  }
}
