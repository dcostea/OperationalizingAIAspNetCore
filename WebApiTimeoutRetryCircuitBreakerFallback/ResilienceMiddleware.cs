using FakeChatClientKit;
using Microsoft.Extensions.AI;
using System.Net;

namespace WebApiRetryCircuitBreakerFallback;

/// <summary>
/// Pure delegate middleware strategies for IChatClient resilience with graceful degradation.
///
/// Pattern: Use(Func&lt;messages, options, innerClient, ct, Task&lt;ChatResponse&gt;&gt;, null)
///
/// Each method directly implements the delegate signature — passed as a method group,
/// the same pattern as ChatClientResponses.EnforceTokenBudget.
///
/// Pipeline order when composed via .AsBuilder().Use() (first registered = outermost):
///   Fallback       — graceful degradation cascade: secondary model → static degraded message
///   CircuitBreaker — fails fast after N consecutive failures
///   Retry          — retries transient faults with exponential back-off
///   Timeout        — bounds each individual primary-provider call
///
/// Graceful degradation is implemented by the Fallback strategy:
/// the system never returns an error to the caller — it consciously reduces what it offers
/// (downgraded model, then static message) rather than refusing to answer.
/// Each tier is a deliberate quality trade-off, not an accident.
/// </summary>
public class ResilienceMiddleware(IServiceProvider services)
{
  private readonly ResilientChatClientOptions _options =
    services.GetRequiredService<ResilientChatClientOptions>();
  private readonly ILoggerFactory _loggerFactory =
    services.GetRequiredService<ILoggerFactory>();

  // Inline last-known-good cache: prompt → (text, cachedAt).
  // Written on every successful primary call; read as Tier 1 degradation.
  private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Text, DateTimeOffset CachedAt)>
    _responseCache = new(StringComparer.OrdinalIgnoreCase);

  // ----------------------------------------------------------------------------
  // Timeout
  // ----------------------------------------------------------------------------
  public async Task<ChatResponse> Timeout(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ILogger logger = _loggerFactory.CreateLogger("Resilience.Timeout");
    using CancellationTokenSource cts =
      CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    cts.CancelAfter(_options.AttemptTimeout);

    try
    {
      return await innerClient.GetResponseAsync(messages, options, cts.Token);
    }
    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
      logger.LogError("[TIMEOUT] Timeout fired after {Timeout}.", _options.AttemptTimeout);
      throw new TimeoutException($"The request timed out after {_options.AttemptTimeout}.");
    }
  }

  // ----------------------------------------------------------------------------
  // Retry
  // ----------------------------------------------------------------------------
  public async Task<ChatResponse> Retry(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ILogger logger = _loggerFactory.CreateLogger("Resilience.Retry");
    int attempt = 0;
    while (true)
    {
      try
      {
        return await innerClient.GetResponseAsync(messages, options, cancellationToken);
      }
      catch (Exception ex) when (
        IsTransient(ex) &&
        attempt < _options.MaxRetryAttempts &&
        !cancellationToken.IsCancellationRequested)
      {
        attempt++;
        TimeSpan delay = TimeSpan
          .FromMilliseconds(_options.RetryBaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));
        logger.LogWarning(
          "[RETRY] Attempt #{Attempt} scheduled. Delay: {DelayMs}ms. Reason: {Exception}",
          attempt, Math.Round(delay.TotalMilliseconds), ex.GetType().Name);
        await Task.Delay(delay, cancellationToken);
      }
    }
  }
  // ----------------------------------------------------------------------------
  // Circuit Breaker: Closed -> Open after N consecutive failures.
  // Open -> Half-Open after BreakDuration. One probe in Half-Open:
  //   success -> Closed (counter reset), failure -> back to Open.
  // ----------------------------------------------------------------------------
  // NOTE: no thread-safety — intentional for demo clarity
  private int _consecutiveFailures = 0;
  private CircuitState _state = CircuitState.Closed;
  private DateTimeOffset _openedAt = DateTimeOffset.MinValue;

  public async Task<ChatResponse> CircuitBreaker(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ILogger logger = _loggerFactory.CreateLogger("Resilience.CircuitBreaker");

    if (_state == CircuitState.Open)
    {
      if (DateTimeOffset.UtcNow - _openedAt < _options.BreakDuration)
      {
        double remaining = (_options.BreakDuration - (DateTimeOffset.UtcNow - _openedAt)).TotalSeconds;
        throw new CircuitOpenException(
          $"Circuit is open; provider unavailable for another {remaining:F1}s.");
      }
      _state = CircuitState.HalfOpen;
      logger.LogWarning("[CIRCUIT STATE: HALF-OPEN] Sending one probe request to test provider health...");
    }

    try
    {
      ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);
      _consecutiveFailures = 0;
      if (_state == CircuitState.HalfOpen)
      {
        _state = CircuitState.Closed;
        logger.LogInformation("[CIRCUIT STATE: CLOSED] Circuit closed - provider is healthy again");
      }
      return response;
    }
    catch (Exception ex) when (IsTransient(ex))
    {
      _consecutiveFailures++;
      if (_state == CircuitState.HalfOpen)
      {
        _state = CircuitState.Open;
        _openedAt = DateTimeOffset.UtcNow;
        logger.LogWarning("[CIRCUIT STATE: OPEN] Probe failed; circuit reopened for {BreakDuration}s",
          _options.BreakDuration.TotalSeconds);
      }
      else if (_state == CircuitState.Closed && _consecutiveFailures >= _options.FailureThreshold)
      {
        _state = CircuitState.Open;
        _openedAt = DateTimeOffset.UtcNow;
        logger.LogWarning("[CIRCUIT STATE: OPEN] Circuit opened for {BreakDuration}s - {Failures} consecutive failures",
          _options.BreakDuration.TotalSeconds, _consecutiveFailures);
      }
      throw;
    }
  }

  // ----------------------------------------------------------------------------
  // Fallback — graceful degradation cascade (outermost strategy).
  //
  // The system never surfaces a raw error to the caller. Instead it steps down
  // through tiers, each one a deliberate quality trade-off:
  //   Tier 1 — cached last-known-good:     same model, not real-time
  //   Tier 2 — secondary (downgraded) model: real-time, lower capability
  //   Tier 3 — static degraded message:      minimal, but never a crash
  //
  // On every successful primary call the response is stored in LastResponseCache
  // so Tier 1 is available if the primary later becomes unavailable.
  // ----------------------------------------------------------------------------
  public async Task<ChatResponse> Fallback(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ILogger logger = _loggerFactory.CreateLogger("Resilience.Fallback");
    FakeChatClient secondary = services.GetRequiredKeyedService<FakeChatClient>("secondary");

    // Extract the user prompt once — used both as the cache key and for logging.
    string userPrompt = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;

    try
    {
      ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);

      // Keep the cache warm on every successful primary response.
      _responseCache[userPrompt] = (response.Text, DateTimeOffset.UtcNow);

      return response;
    }
    catch (Exception ex) when (ex is CircuitOpenException || IsTransient(ex))
    {
      // [FALLBACK] = the mechanism: an exception escaped the inner pipeline.
      logger.LogWarning("[FALLBACK] Triggered by: {ExceptionType} — starting degradation cascade",
        ex.GetType().Name);

      // --- Tier 1: Cached last-known-good response --------------------------------
      if (_responseCache.TryGetValue(userPrompt, out (string Text, DateTimeOffset CachedAt) entry)
          && DateTimeOffset.UtcNow - entry.CachedAt <= _options.CacheTtl)
      {
        TimeSpan age = DateTimeOffset.UtcNow - entry.CachedAt;
        string? cachedText = entry.Text;
        logger.LogWarning("[DEGRADATION: TIER 1] Serving cached last-known-good response (age: {Age:F1}s)",
          age.TotalSeconds);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, $"[CACHED] {cachedText}"));
      }

      logger.LogWarning("[DEGRADATION: TIER 1] Cache miss — no cached response available for this prompt");  

      // --- Tier 2: Secondary (downgraded) model ----------------------------------
      try
      {
        ChatResponse secondaryResponse = await secondary.GetResponseAsync(
          messages, options, cancellationToken);
        // [DEGRADATION: TIER 2] = the quality result: caller receives a downgraded-model response.
        logger.LogWarning("[DEGRADATION: TIER 2] Secondary model responded — caller receives downgraded response");
        return secondaryResponse;
      }
      catch (Exception secondaryEx)
      {
        // [FALLBACK] again — the mechanism continues because tier 2 also failed.
        logger.LogError("[FALLBACK] Secondary model also failed: {Exception}",
          secondaryEx.Message);
      }

      // --- Tier 3: Static degraded message ---------------------------------------
      // [DEGRADATION: TIER 3] = the quality result: caller receives a static degraded message.
      logger.LogError("[DEGRADATION: TIER 3] All options exhausted — returning static degraded message");
      return new ChatResponse(new ChatMessage(
        ChatRole.Assistant,
        "The AI service is temporarily unavailable. Please try again later."));
    }
  }

  // ----------------------------------------------------------------------------
  // Private helpers
  // ----------------------------------------------------------------------------

  private enum CircuitState { Closed, Open, HalfOpen }

  private static bool IsTransient(Exception ex)
    => ex is TimeoutException
    || ex is HttpRequestException { StatusCode: null or HttpStatusCode.TooManyRequests }
    || ex is HttpRequestException http && (int)http.StatusCode! >= 500;
}