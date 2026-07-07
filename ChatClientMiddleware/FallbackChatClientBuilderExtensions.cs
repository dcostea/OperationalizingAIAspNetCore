using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace ChatClientMiddleware;

/// <summary>
/// Pure middleware function for IChatClient graceful degradation. The last-known-good
/// response cache lives in a local captured by the returned delegate instead of a class field.
///
/// Pipeline order when composed via .AsBuilder().Use() (first registered = outermost):
///   Fallback       — graceful degradation cascade: secondary model → static degraded message
///   CircuitBreaker — fails fast after N consecutive failures
///   Retry          — retries transient faults with exponential back-off
///   Timeout        — bounds each individual primary-provider call
///
/// Graceful degradation is implemented by this strategy: the system never returns an
/// error to the caller — it consciously reduces what it offers (downgraded model, then
/// static message) rather than refusing to answer. Each tier is a deliberate quality
/// trade-off, not an accident.
///
///   Tier 1 — cached last-known-good:      same model, not real-time
///   Tier 2 — secondary (downgraded) model: real-time, lower capability
///   Tier 3 — static degraded message:      minimal, but never a crash
///
/// On every successful primary call the response is stored in the cache, timestamped, so
/// Tier 1 is available if the primary later becomes unavailable. The cache never expires
/// on its own — the returned text reports its age so the caller can decide whether to keep
/// reusing it or send a different prompt (a guaranteed miss) to exercise Tier 2/3.
/// </summary>
public static class FallbackChatClientBuilderExtensions
{
  private sealed record CacheEntry(string ResponseText, DateTimeOffset CachedAt);

  public static ChatClientBuilder UseFallback(
    this ChatClientBuilder builder, IChatClient secondary, string degradedMessage, ILogger? logger = null)
  {
    // Inline last-known-good cache: prompt → (response text, timestamp).
    // Written on every successful primary call; read as Tier 1 degradation.
    ConcurrentDictionary<string, CacheEntry> responseCache = new(StringComparer.OrdinalIgnoreCase);

    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        // Extract the user prompt once — used as the cache key for Tier 1.
        string userPrompt = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;

        try
        {
          ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);

          // Keep the cache warm on every successful primary response.
          responseCache[userPrompt] = new CacheEntry(response.Text, DateTimeOffset.UtcNow);

          return response;
        }
        catch (Exception ex) when (ex is CircuitOpenException || TransientFaultClassifier.IsTransient(ex))
        {
          // [FALLBACK] = the mechanism: an exception escaped the inner pipeline.
          logger?.LogWarning("[FALLBACK] Triggered by: {ExceptionMessage} — starting degradation cascade",
            ex.Message);

          // --- Tier 1: Cached last-known-good response --------------------------------
          if (responseCache.TryGetValue(userPrompt, out CacheEntry? cached))
          {
            TimeSpan age = DateTimeOffset.UtcNow - cached.CachedAt;

            // [FALLBACK: TIER 1] = the quality result: caller receives a cached, possibly stale response.
            logger?.LogWarning(
              "[FALLBACK: TIER 1] Cache hit — serving cached last-known-good response ({AgeSeconds:F1}s old)",
              age.TotalSeconds);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant,
              $"[CACHED {age.TotalSeconds:F1}s ago] {cached.ResponseText}"));
          }

          logger?.LogWarning(
            "[FALLBACK: TIER 1] Cache miss — no cached response available for this prompt (send a different prompt to exercise Tier 2/3)");

          // --- Tier 2: Secondary (downgraded) model ----------------------------------
          try
          {
            ChatResponse secondaryResponse = await secondary.GetResponseAsync(
              messages, options, cancellationToken);
            // [FALLBACK: TIER 2] = the quality result: caller receives a downgraded-model response.
            logger?.LogWarning("[FALLBACK: TIER 2] Secondary model responded — caller receives downgraded response");
            return secondaryResponse;
          }
          catch (Exception secondaryEx) when (secondaryEx is not OperationCanceledException)
          {
            // [FALLBACK: TIER 2] = the mechanism: secondary model failed too — cascade continues to Tier 3.
            logger?.LogError("[FALLBACK: TIER 2] Secondary model failed: {Exception} — falling through to Tier 3",
              secondaryEx.Message);
          }

          // --- Tier 3: Static degraded message ---------------------------------------
          // [FALLBACK: TIER 3] = the quality result: caller receives a static degraded message.
          logger?.LogError("[FALLBACK: TIER 3] All options exhausted — returning static degraded message");
          return new ChatResponse(new ChatMessage(ChatRole.Assistant, degradedMessage));
        }
      },
      getStreamingResponseFunc: null);
  }
}
