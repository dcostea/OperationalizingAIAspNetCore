using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Fallback;
using Polly.Retry;
using Polly.Timeout;
using System.Collections.Concurrent;
using System.ClientModel;

namespace WebApiTimeoutRetryCircuitBreakerFallback;

/// <summary>
/// An IChatClient decorator that protects AI service calls with a Polly v8 resilience pipeline:
/// fallback (cache → model downgrade → static message) → circuit breaker → retry → per-attempt timeout.
///
/// Pipeline execution order (first added = outermost):
///   Fallback → Circuit Breaker → Retry → Timeout → primary provider
///
/// Fallback cascade (triggered when all retries + circuit breaker are exhausted):
///   Step 1 — Cache hit:    Return the last known-good primary response for this prompt.
///   Step 2 — Cache miss:   Call the secondary (downgraded) model.
///   Step 3 — Both failed:  Return a static degraded message as last resort.
///
/// Because the Fallback is outermost, BrokenCircuitException, TimeoutRejectedException,
/// and transient ClientResultException never escape to the API layer — the Fallback absorbs them.
/// </summary>
public sealed class ResilientChatClient : IChatClient
{
  private sealed record CacheEntry(string ResponseText, DateTimeOffset CachedAt);

  // Keys used to pass per-call context through Polly's ResilienceContext.Properties
  // so that ExecuteFallbackAsync can access messages without capturing a shared mutable field.
  private static readonly ResiliencePropertyKey<IEnumerable<ChatMessage>> MessagesKey
    = new("fallback.messages");
  private static readonly ResiliencePropertyKey<ChatOptions?> ChatOptionsKey
    = new("fallback.chatOptions");

  private readonly IChatClient _primary;
  private readonly IChatClient _secondary;
  private readonly ResiliencePipeline<ChatResponse> _pipeline;
  private readonly ILogger<ResilientChatClient> _logger;

  // Simple in-memory cache: trimmed last user message → (last known-good response text, timestamp).
  // In production, prefer IMemoryCache with a sliding TTL and a size limit.
  private readonly ConcurrentDictionary<string, CacheEntry> _responseCache
    = new(StringComparer.OrdinalIgnoreCase);
  private readonly ConcurrentQueue<string> _cacheInsertionOrder = new();
  private readonly int _cacheCapacity;

  public ResilientChatClient(
    IChatClient primary,
    IChatClient secondary,
    ResilientChatClientOptions options,
    ILoggerFactory loggerFactory)
  {
    _primary = primary;
    _secondary = secondary;
    _cacheCapacity = options.ResponseCacheCapacity;
    _logger = loggerFactory.CreateLogger<ResilientChatClient>();

    // IMPORTANT: Strategy order matters in Polly pipelines.
    // Strategies added FIRST execute OUTERMOST (intercepting calls first).
    // Order: Fallback (outermost) → Circuit Breaker → Retry → Timeout (innermost per-attempt).
    ResiliencePipelineBuilder<ChatResponse> builder = new();

    // Fallback FIRST (outermost): catches any failure that survives CB + Retry + Timeout,
    // and also catches BrokenCircuitException when the circuit is already OPEN (fail-fast path).
    builder.AddFallback(new FallbackStrategyOptions<ChatResponse>
    {
      ShouldHandle = new PredicateBuilder<ChatResponse>()
        .Handle<ClientResultException>(IsTransient)
        .Handle<TimeoutRejectedException>()
        .Handle<BrokenCircuitException>(),
      FallbackAction = ExecuteFallbackAsync,
      OnFallback = args =>
      {
        _logger.LogWarning(
          "[FALLBACK] Triggered by: {ExceptionMessage} — starting degradation cascade",
          args.Outcome.Exception?.Message ?? "unknown");
        return default;
      }
    });

    // Circuit breaker SECOND (inside fallback, outermost of the inner pipeline):
    // fails fast when the provider is unhealthy (>FailureRatio% failures in SamplingDuration).
    builder.AddCircuitBreaker(new CircuitBreakerStrategyOptions<ChatResponse>
    {
      ShouldHandle = new PredicateBuilder<ChatResponse>()
        .Handle<ClientResultException>(IsTransient)
        .Handle<TimeoutRejectedException>(),
      FailureRatio = options.FailureRatio,
      SamplingDuration = options.SamplingDuration,
      MinimumThroughput = options.MinimumThroughput,
      BreakDuration = options.BreakDuration,
      OnOpened = context =>
      {
        _logger.LogWarning(
          "[CIRCUIT STATE: OPEN] Circuit opened for {BreakDuration}s — too many failures detected",
          context.BreakDuration.TotalSeconds);
        return default;
      },
      OnHalfOpened = _ =>
      {
        _logger.LogWarning("[CIRCUIT STATE: HALF-OPEN] Sending one probe request to test provider health...");
        return default;
      },
      OnClosed = _ =>
      {
        _logger.LogInformation("[CIRCUIT STATE: CLOSED] Circuit closed — provider is healthy again");
        return default;
      }
    });

    if (options.MaxRetryAttempts > 0)
    {
      // Retry THIRD (executes inside circuit breaker): retries transient faults with exponential backoff.
      builder.AddRetry(new RetryStrategyOptions<ChatResponse>
      {
        ShouldHandle = new PredicateBuilder<ChatResponse>()
          .Handle<ClientResultException>(IsTransient)
          .Handle<TimeoutRejectedException>(),
        MaxRetryAttempts = options.MaxRetryAttempts,
        Delay = options.RetryBaseDelay,
        BackoffType = DelayBackoffType.Exponential,
        OnRetry = context =>
        {
          _logger.LogWarning(
            "[RETRY] Attempt #{Attempt} scheduled. Delay: {DelayMs}ms. Reason: {ExceptionMessage}",
            context.AttemptNumber + 1,
            Math.Round(context.RetryDelay.TotalMilliseconds, 0),
            context.Outcome.Exception?.Message ?? "Unknown");
          return default;
        }
      });
    }

    if (options.AttemptTimeout > TimeSpan.Zero)
    {
      // Timeout LAST (innermost, per-attempt): bounds each individual call to the primary provider.
      builder.AddTimeout(new TimeoutStrategyOptions
      {
        Timeout = options.AttemptTimeout,
        OnTimeout = args =>
        {
          _logger.LogError("[TIMEOUT] Timeout fired after {Timeout}.", args.Timeout);
          return ValueTask.CompletedTask;
        }
      });
    }

    _pipeline = builder.Build();
  }

  public async Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    // Pass per-call data through context properties so ExecuteFallbackAsync can access messages
    // without capturing a shared mutable field (keeps the pattern thread-safe).
    ResilienceContext ctx = ResilienceContextPool.Shared.Get(cancellationToken);
    ctx.Properties.Set(MessagesKey, messages);
    ctx.Properties.Set(ChatOptionsKey, options);

    try
    {
      ChatResponse response = await _pipeline.ExecuteAsync(
        resCtx => new ValueTask<ChatResponse>(
          _primary.GetResponseAsync(messages, options, resCtx.CancellationToken)),
        ctx);

      // Cache successful primary responses so the Fallback can serve them on future failures.
      // Fallback-sourced responses are not cached (they already carry a "fallback" key).
      bool isFallbackResponse = response.AdditionalProperties?.ContainsKey("fallback") is true;
      if (!isFallbackResponse)
      {
        response.AdditionalProperties ??= new AdditionalPropertiesDictionary();
        response.AdditionalProperties.TryAdd("fallback", "none");

        CacheResponse(GetCacheKey(messages), response);
      }

      return response;
    }
    finally
    {
      ResilienceContextPool.Shared.Return(ctx);
    }
  }

  public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
    => throw new NotSupportedException("Streaming is not supported in this sample.");

  public object? GetService(Type serviceType, object? serviceKey = null)
    => _primary.GetService(serviceType, serviceKey);

  public void Dispose() => _primary.Dispose();

  // -------------------------------------------------------------------------
  // Fallback cascade
  // -------------------------------------------------------------------------

  /// <summary>
  /// Three-step fallback cascade: cache → secondary model → static degraded message.
  /// Receives messages via ResilienceContext.Properties set before ExecuteAsync.
  /// </summary>
  private async ValueTask<Outcome<ChatResponse>> ExecuteFallbackAsync(
    FallbackActionArguments<ChatResponse> args)
  {
    IEnumerable<ChatMessage> messages = args.Context.Properties.GetValue(MessagesKey, []);
    ChatOptions? chatOptions = args.Context.Properties.GetValue(ChatOptionsKey, null);
    string cacheKey = GetCacheKey(messages);

    // Step 1: Cache hit — serve the last known-good primary response for this exact prompt.
    if (_responseCache.TryGetValue(cacheKey, out CacheEntry? cached))
    {
      TimeSpan age = DateTimeOffset.UtcNow - cached.CachedAt;

      _logger.LogWarning(
        "[FALLBACK: TIER 1] Cache hit — serving cached last-known-good response ({AgeSeconds:F1}s old)",
        age.TotalSeconds);

      ChatResponse cachedCopy = new(new ChatMessage(ChatRole.Assistant,
        $"[CACHED {age.TotalSeconds:F1}s ago] {cached.ResponseText}"));
      cachedCopy.AdditionalProperties = new AdditionalPropertiesDictionary { ["fallback"] = "cache" };
      return Outcome.FromResult(cachedCopy);
    }

    _logger.LogWarning(
      "[FALLBACK: TIER 1] Cache miss — no cached response available for this prompt (send a different prompt to exercise Tier 2/3)");

    // Step 2: Cache miss — try the secondary (downgraded) model.
    // The secondary is called directly (no pipeline) since it simulates a lighter, more reliable model.
    try
    {
      ChatResponse secondary = await _secondary.GetResponseAsync(
        messages, chatOptions, args.Context.CancellationToken);
      secondary.AdditionalProperties ??= new AdditionalPropertiesDictionary();
      secondary.AdditionalProperties["fallback"] = "model-downgrade";
      _logger.LogWarning("[FALLBACK: TIER 2] Secondary model responded — caller receives downgraded response");
      return Outcome.FromResult(secondary);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      _logger.LogError(
        "[FALLBACK: TIER 2] Secondary model failed: {ExceptionMessage} — falling through to Tier 3",
        ex.Message);
    }

    // Step 3: Both primary and secondary are unavailable — last resort static message.
    _logger.LogError("[FALLBACK: TIER 3] All options exhausted — returning static degraded message");
    ChatResponse degraded = new(new ChatMessage(
      ChatRole.Assistant,
      "The AI service is temporarily unavailable. Please try again later."));
    degraded.AdditionalProperties = new AdditionalPropertiesDictionary { ["fallback"] = "degraded-message" };
    return Outcome.FromResult(degraded);
  }

  // -------------------------------------------------------------------------
  // Cache helpers
  // -------------------------------------------------------------------------

  private void CacheResponse(string cacheKey, ChatResponse response)
  {
    // Evict the oldest entry before inserting when at capacity.
    if (_responseCache.Count >= _cacheCapacity
        && _cacheInsertionOrder.TryDequeue(out string? evictKey))
    {
      _responseCache.TryRemove(evictKey, out _);
    }

    _responseCache[cacheKey] = new CacheEntry(response.Text, DateTimeOffset.UtcNow);
    _cacheInsertionOrder.Enqueue(cacheKey);
  }

  // -------------------------------------------------------------------------
  // Static helpers
  // -------------------------------------------------------------------------

  private static string GetCacheKey(IEnumerable<ChatMessage> messages)
    => messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text?.Trim() ?? string.Empty;

  private static bool IsTransient(ClientResultException exception)
    => exception.Status == 0 // no response received
    || exception.Status == 408
    || exception.Status == 429
    || exception.Status >= 500;
}
