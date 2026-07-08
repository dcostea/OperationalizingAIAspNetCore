using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Fallback;
using Polly.Timeout;
using System.Collections.Concurrent;

namespace HybridChatClientMiddleware;

/// <summary>
/// Pure middleware function for IChatClient graceful degradation — Polly's fallback
/// strategy in a single-strategy pipeline, built once and captured by the middleware
/// closure together with the last-known-good response cache.
///
/// Pipeline order when composed via .AsBuilder().Use() (first registered = outermost):
///   Fallback       — graceful degradation cascade: cache → secondary model → static message
///   CircuitBreaker — fails fast while the circuit is OPEN (BrokenCircuitException)
///   Retry          — retries transient faults with exponential back-off
///   Timeout        — bounds each individual attempt (TimeoutRejectedException)
///
/// Graceful degradation tiers (each a deliberate quality trade-off, never a crash):
///   Tier 1 — cached last-known-good:       same model, not real-time
///   Tier 2 — secondary (downgraded) model: real-time, lower capability
///   Tier 3 — static degraded message:      minimal, but never an error
///
/// Because FallbackAction is configured once at pipeline-build time, the per-call
/// messages/options travel through ResilienceContext.Properties. The cache is written
/// inside the execute callback: only genuine primary successes flow through it
/// (fallback results are produced by FallbackAction outside the callback), so no
/// marker is needed to avoid caching degraded responses.
/// </summary>
public static class FallbackChatClientBuilderExtensions
{
  private sealed record CacheEntry(string ResponseText, DateTimeOffset CachedAt);

  // Keys used to pass per-call data through Polly's ResilienceContext.Properties so
  // FallbackAction can access the current messages/options without shared mutable state.
  private static readonly ResiliencePropertyKey<IEnumerable<ChatMessage>> MessagesKey
    = new("fallback.messages");
  private static readonly ResiliencePropertyKey<ChatOptions?> ChatOptionsKey
    = new("fallback.chatOptions");

  public static ChatClientBuilder UseFallback(
    this ChatClientBuilder builder, IChatClient secondary, string degradedMessage, ILogger? logger = null)
  {
    // Inline last-known-good cache: prompt → (response text, timestamp).
    // Written on every successful primary call; read as Tier 1 degradation.
    // In production, prefer IMemoryCache with a sliding TTL and a size limit.
    ConcurrentDictionary<string, CacheEntry> responseCache = new(StringComparer.OrdinalIgnoreCase);

    ResiliencePipeline<ChatResponse> pipeline = new ResiliencePipelineBuilder<ChatResponse>()
      .AddFallback(new FallbackStrategyOptions<ChatResponse>
      {
        ShouldHandle = new PredicateBuilder<ChatResponse>()
          .Handle<HttpRequestException>(TransientFaultClassifier.IsTransient)
          .Handle<TimeoutRejectedException>()
          .Handle<BrokenCircuitException>(),
        OnFallback = args =>
        {
          // [FALLBACK] = the mechanism: an exception escaped the inner pipeline.
          logger?.LogWarning(
            "[FALLBACK] Triggered by: {ExceptionMessage} — starting degradation cascade",
            args.Outcome.Exception?.Message ?? "unknown");
          return ValueTask.CompletedTask;
        },
        FallbackAction = async args =>
        {
          IEnumerable<ChatMessage> messages = args.Context.Properties.GetValue(MessagesKey, []);
          ChatOptions? chatOptions = args.Context.Properties.GetValue(ChatOptionsKey, null);
          string userPrompt = GetCacheKey(messages);

          // --- Tier 1: Cached last-known-good response --------------------------------
          if (responseCache.TryGetValue(userPrompt, out CacheEntry? cached))
          {
            TimeSpan age = DateTimeOffset.UtcNow - cached.CachedAt;

            // [FALLBACK: TIER 1] = the quality result: caller receives a cached, possibly stale response.
            logger?.LogWarning(
              "[FALLBACK: TIER 1] Cache hit — serving cached last-known-good response ({AgeSeconds:F1}s old)",
              age.TotalSeconds);
            return Outcome.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
              $"[CACHED {age.TotalSeconds:F1}s ago] {cached.ResponseText}")));
          }

          logger?.LogWarning(
            "[FALLBACK: TIER 1] Cache miss — no cached response available for this prompt (send a different prompt to exercise Tier 2/3)");

          // --- Tier 2: Secondary (downgraded) model ----------------------------------
          try
          {
            ChatResponse secondaryResponse = await secondary.GetResponseAsync(
              messages, chatOptions, args.Context.CancellationToken);

            // [FALLBACK: TIER 2] = the quality result: caller receives a downgraded-model response.
            logger?.LogWarning("[FALLBACK: TIER 2] Secondary model responded — caller receives downgraded response");
            return Outcome.FromResult(secondaryResponse);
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
          return Outcome.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, degradedMessage)));
        }
      })
      .Build();

    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        // Rent a context so the per-call messages/options can flow to FallbackAction.
        ResilienceContext context = ResilienceContextPool.Shared.Get(cancellationToken);
        context.Properties.Set(MessagesKey, messages);
        context.Properties.Set(ChatOptionsKey, options);

        try
        {
          return await pipeline.ExecuteAsync(
            async resilienceContext =>
            {
              ChatResponse response = await innerClient.GetResponseAsync(
                messages, options, resilienceContext.CancellationToken);

              // Keep the cache warm on every successful primary response. Only genuine
              // primary successes reach this line — fallback results never pass through
              // the execute callback.
              responseCache[GetCacheKey(messages)] = new CacheEntry(response.Text, DateTimeOffset.UtcNow);

              return response;
            },
            context);
        }
        finally
        {
          ResilienceContextPool.Shared.Return(context);
        }
      },
      getStreamingResponseFunc: null);
  }

  private static string GetCacheKey(IEnumerable<ChatMessage> messages)
    => messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text?.Trim() ?? string.Empty;
}
