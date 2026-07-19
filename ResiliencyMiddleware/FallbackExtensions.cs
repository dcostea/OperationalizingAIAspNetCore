using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Fallback;
using Polly.Timeout;
using System.ClientModel;
using System.Collections.Concurrent;

namespace ResiliencyMiddleware;

/// <summary>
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
public static class FallbackExtensions
{
  private sealed record CacheEntry(string ResponseText, DateTimeOffset CachedAt);

  // Keys used to pass per-call data through Polly's ResilienceContext.Properties so
  // FallbackAction can access the current messages/options without shared mutable state.
  private static readonly ResiliencePropertyKey<IEnumerable<ChatMessage>> MessagesKey
    = new("fallback.messages");
  private static readonly ResiliencePropertyKey<ChatOptions?> ChatOptionsKey
    = new("fallback.chatOptions");

  public static ChatClientBuilder UseFallback(
    this ChatClientBuilder builder,
    IChatClient secondary, 
    string degradedMessage, 
    ILogger? logger = null)
  {
    // Inline last-known-good cache: prompt → (response text, timestamp).
    // Written only for complete primary responses; read as Tier 1 degradation.
    // In production, prefer IMemoryCache with a sliding TTL and a size limit.
    ConcurrentDictionary<string, CacheEntry> responseCache = new(StringComparer.OrdinalIgnoreCase);

    ResiliencePipeline<ChatResponse> pipeline = new ResiliencePipelineBuilder<ChatResponse>()
      .AddFallback(new FallbackStrategyOptions<ChatResponse>
      {
        ShouldHandle = new PredicateBuilder<ChatResponse>()
          .Handle<ClientResultException>(TransientFaultClassifier.IsTransient)
          .Handle<TimeoutRejectedException>()
          .Handle<BrokenCircuitException>(),
        OnFallback = args =>
        {
          // [FALLBACK] = the mechanism: an exception escaped the inner pipeline.
          logger?.LogWarning(
            $"[FALLBACK DEGRADATION] {{ExceptionMessage}}",
            args.Outcome.Exception?.Message ?? "unknown");
          return ValueTask.CompletedTask;
        },
        FallbackAction = GetFallbackResponseAsync
      })
      .Build();

    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        async ValueTask<ChatResponse> GetPrimaryResponseAsync(ResilienceContext resilienceContext)
        {
          ChatResponse response = await innerClient.GetResponseAsync(
            messages, options, resilienceContext.CancellationToken);

          // Only a normal model completion is last-known-good. Truncated or otherwise
          // incomplete responses must not displace a complete cached answer.
          if (response.FinishReason == ChatFinishReason.Stop)
          {
            string prompt = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text?.Trim() ?? string.Empty;
            responseCache[prompt] = new CacheEntry(response.Text, DateTimeOffset.UtcNow);
          }

          return response;
        }

        // Rent a context so the per-call messages/options can flow to FallbackAction.
        ResilienceContext context = ResilienceContextPool.Shared.Get(cancellationToken);
        context.Properties.Set(MessagesKey, messages);
        context.Properties.Set(ChatOptionsKey, options);

        try
        {
          return await pipeline.ExecuteAsync(GetPrimaryResponseAsync, context);
        }
        finally
        {
          ResilienceContextPool.Shared.Return(context);
        }
      },
      getStreamingResponseFunc: null);

    async ValueTask<Outcome<ChatResponse>> GetFallbackResponseAsync(FallbackActionArguments<ChatResponse> args)
    {
      IEnumerable<ChatMessage> messages = args.Context.Properties.GetValue(MessagesKey, []);
      ChatOptions? chatOptions = args.Context.Properties.GetValue(ChatOptionsKey, null);
      string userPrompt = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text?.Trim() ?? string.Empty;

      // --- Tier 1: Cached last-known-good response --------------------------------
      if (responseCache.TryGetValue(userPrompt, out CacheEntry? cached))
      {
        TimeSpan age = DateTimeOffset.UtcNow - cached.CachedAt;
        string cacheDescription = $"Cached response ({age.TotalSeconds:F1} s old).";

        // [FALLBACK: TIER 1] = the quality result: caller receives a cached, possibly stale response.
        logger?.LogWarning(
          $"[FALLBACK: TIER 1] {{Message}}",
          cacheDescription);
        return Outcome.FromResult(new ChatResponse(new ChatMessage(
          ChatRole.Assistant,
          $"[FALLBACK: TIER 1] {cacheDescription} {cached.ResponseText}"))
        {
          FinishReason = ChatFinishReason.Stop,
        });
      }

      logger?.LogWarning(
        $"[FALLBACK: TIER 1] Cache miss — trying secondary provider.");

      // --- Tier 2: Secondary (downgraded) model ----------------------------------
      try
      {
        ChatResponse secondaryResponse = await secondary.GetResponseAsync(
          messages, chatOptions, args.Context.CancellationToken);

        if (secondaryResponse.FinishReason != ChatFinishReason.Stop)
        {
          logger?.LogWarning(
            $"[FALLBACK: TIER 2] Secondary response was incomplete (finish reason: {{FinishReason}}) — using static response.",
            secondaryResponse.FinishReason?.ToString() ?? "unknown");
        }
        else
        {
          const string secondaryDescription = "Secondary provider response.";

          // [FALLBACK: TIER 2] = the quality result: caller receives a downgraded-model response.
          logger?.LogWarning(
            $"[FALLBACK: TIER 2] {{Message}}",
            secondaryDescription);
          return Outcome.FromResult(new ChatResponse(new ChatMessage(
            ChatRole.Assistant,
            $"[FALLBACK: TIER 2] {secondaryDescription} [DOWNGRADED MODEL] '{secondaryResponse.Text}'"))
          {
            FinishReason = ChatFinishReason.Stop,
          });
        }
      }
      catch (Exception secondaryEx) when (secondaryEx is not OperationCanceledException)
      {
        // [FALLBACK: TIER 2] = the mechanism: secondary model failed too — cascade continues to Tier 3.
        logger?.LogWarning(
          $"[FALLBACK: TIER 2] Secondary failed — using static response; {{Message}}",
          secondaryEx.Message);
      }

      // --- Tier 3: Static degraded message ---------------------------------------
      // [FALLBACK: TIER 3] = the quality result: caller receives a static degraded message.
      const string staticDescription = "Static degraded response.";
      logger?.LogWarning(
        $"[FALLBACK: TIER 3] {{Message}}",
        staticDescription);
      return Outcome.FromResult(new ChatResponse(new ChatMessage(
        ChatRole.Assistant,
        $"[FALLBACK: TIER 3] {staticDescription} {degradedMessage}"))
      {
        FinishReason = ChatFinishReason.Stop,
      });
    }
  }
}
