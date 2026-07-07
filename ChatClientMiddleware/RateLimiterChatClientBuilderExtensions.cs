using System.Diagnostics;
using System.Threading.RateLimiting;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace ChatClientMiddleware;

/// <summary>
/// Pure middleware function for IChatClient client-side rate limiting — no class, no state
/// beyond the limiter instance captured in the closure, just a delegate.
///
/// Shapes outbound calls to match the provider's own quota so the client never sends a
/// request that is guaranteed to be rejected downstream. Uses a fixed-window limiter, which
/// mirrors the evaluation-window semantics of a typical requests-per-minute provider quota.
/// </summary>
public static class RateLimiterChatClientBuilderExtensions
{
  /// <summary>
  /// Limits outbound calls to <paramref name="permitLimit"/> per <paramref name="window"/>.
  /// Rejected calls throw <see cref="RateLimitRejectedException"/> WITHOUT calling the inner
  /// client, so the provider is never contacted once the local budget is exhausted.
  /// </summary>
  public static ChatClientBuilder UseRateLimiter(
    this ChatClientBuilder builder, int permitLimit, TimeSpan window, int queueLimit = 0, ILogger? logger = null)
  {
    FixedWindowRateLimiter rateLimiter = new(new FixedWindowRateLimiterOptions
    {
      PermitLimit = permitLimit,
      Window = window,
      QueueLimit = queueLimit,
      QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
      AutoReplenishment = true
    });

    // FixedWindowRateLimiter's own RetryAfter lease metadata is NOT a countdown to the next
    // replenishment - replenishment is all-or-nothing, so the lease only reports how many WHOLE
    // windows must pass (Window * 1, at minimum), never the partial time left in the current one.
    // Tracking the window start ourselves lets the demo report the real time remaining.
    Stopwatch windowClock = Stopwatch.StartNew();

    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        using RateLimitLease lease = await rateLimiter.AcquireAsync(1, cancellationToken);

        if (!lease.IsAcquired)
        {
          TimeSpan retryAfter = TimeUntilNextReplenishment(windowClock.Elapsed, window);
          int retryAfterSeconds = (int)Math.Ceiling(retryAfter.TotalSeconds);

          logger?.LogWarning(
            "[RATE LIMITER] Local budget exhausted ({PermitLimit} per {WindowSeconds}s). Retry after approximately {RetryAfterSeconds} second(s). Rejecting WITHOUT calling the provider.",
            permitLimit, window.TotalSeconds, retryAfterSeconds);

          throw new RateLimitRejectedException(
            $"Client-side rate limit exceeded: {permitLimit} requests per {window.TotalSeconds:0}s. Retry after approximately {retryAfterSeconds} second(s).",
            retryAfter);
        }

        return await innerClient.GetResponseAsync(messages, options, cancellationToken);
      },
      getStreamingResponseFunc: null);
  }

  /// <summary>
  /// Computes the time remaining until <paramref name="window"/> next resets, given how long the
  /// limiter has been running. Mirrors <see cref="FixedWindowRateLimiter"/>'s internal replenishment
  /// cadence (a fixed, recurring tick every <paramref name="window"/> since the limiter was created)
  /// instead of relying on its non-countdown RetryAfter metadata.
  /// </summary>
  private static TimeSpan TimeUntilNextReplenishment(TimeSpan elapsedSinceStart, TimeSpan window)
  {
    long elapsedTicksIntoWindow = elapsedSinceStart.Ticks % window.Ticks;
    return TimeSpan.FromTicks(window.Ticks - elapsedTicksIntoWindow);
  }
}
