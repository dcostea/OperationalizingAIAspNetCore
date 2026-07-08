using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace ChatClientMiddleware;

/// <summary>
/// Pure middleware function for IChatClient circuit-breaking. State (failure count,
/// circuit state, opened-at timestamp) lives in locals captured by the returned delegate
/// instead of class fields — the middleware itself stays a single delegate value.
///
/// Circuit Breaker: Closed -> Open after N consecutive failures.
/// Open -> Half-Open after BreakDuration. One probe in Half-Open:
///   success -> Closed (counter reset), failure -> back to Open.
/// NOTE: no thread-safety — intentional for demo clarity.
/// </summary>
public static class CircuitBreakerChatClientBuilderExtensions
{
  private enum CircuitState { Closed, Open, HalfOpen }

  public static ChatClientBuilder UseCircuitBreaker(
    this ChatClientBuilder builder, int failureThreshold, TimeSpan breakDuration, ILogger? logger = null)
  {
    int consecutiveFailures = 0;
    CircuitState state = CircuitState.Closed;
    DateTimeOffset openedAt = DateTimeOffset.MinValue;

    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        if (state == CircuitState.Open)
        {
          if (DateTimeOffset.UtcNow - openedAt < breakDuration)
          {
            double remaining = (breakDuration - (DateTimeOffset.UtcNow - openedAt)).TotalSeconds;
            throw new CircuitOpenException(
              $"Circuit is open; provider unavailable for another {remaining:F1}s.");
          }
          state = CircuitState.HalfOpen;
          logger?.LogWarning("[CIRCUIT STATE: HALF-OPEN] Sending one probe request to test provider health...");
        }

        try
        {
          ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);
          consecutiveFailures = 0;
          if (state == CircuitState.HalfOpen)
          {
            state = CircuitState.Closed;
            logger?.LogInformation("[CIRCUIT STATE: CLOSED] Circuit closed - provider is healthy again");
          }
          return response;
        }
        catch (Exception) when (state == CircuitState.HalfOpen)
        {
          // The half-open probe either proves the provider healthy or it doesn't get to
          // close — any failure here reopens the circuit, transient or not.
          consecutiveFailures++;
          state = CircuitState.Open;
          openedAt = DateTimeOffset.UtcNow;
          logger?.LogWarning("[CIRCUIT STATE: OPEN] Probe failed; circuit reopened for {BreakDuration}s",
            breakDuration.TotalSeconds);
          throw;
        }
        catch (Exception ex) when (TransientFaultClassifier.IsTransient(ex))
        {
          consecutiveFailures++;
          if (state == CircuitState.Closed && consecutiveFailures >= failureThreshold)
          {
            state = CircuitState.Open;
            openedAt = DateTimeOffset.UtcNow;
            logger?.LogWarning("[CIRCUIT STATE: OPEN] Circuit opened for {BreakDuration}s - {Failures} consecutive failures",
              breakDuration.TotalSeconds, consecutiveFailures);
          }
          throw;
        }
      },
      getStreamingResponseFunc: null);
  }
}
