using Microsoft.Extensions.AI;
using System.Net;

namespace WebApiCircuitBreaker;

/// <summary>
/// Pure delegate middleware strategies for IChatClient resilience.
///
/// Pattern: Use(Func&lt;messages, options, innerClient, ct, Task&lt;ChatResponse&gt;&gt;, null)
///
/// Each method directly implements the delegate signature — passed as a method group,
/// the same pattern as ChatClientResponses.EnforceTokenBudget.
///
/// Pipeline order when composed via .AsBuilder().Use() (first registered = outermost):
///   CircuitBreaker — fails fast after N consecutive failures
///   Retry          — retries transient faults with exponential back-off
///   Timeout        — bounds each individual primary-provider call
/// </summary>
public class ResilienceMiddleware(IServiceProvider services)
{
  private readonly ResilientChatClientOptions _options =
    services.GetRequiredService<ResilientChatClientOptions>();
  private readonly ILoggerFactory _loggerFactory =
    services.GetRequiredService<ILoggerFactory>();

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
  // NOTE: no thread-safety — intentional for demo clarity
  // ----------------------------------------------------------------------------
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
  // Private helpers
  // ----------------------------------------------------------------------------

  private enum CircuitState { Closed, Open, HalfOpen }

  private static bool IsTransient(Exception ex)
    => ex is TimeoutException
    || ex is HttpRequestException { StatusCode: null or HttpStatusCode.TooManyRequests }
    || ex is HttpRequestException http && (int)http.StatusCode! >= 500;
}
