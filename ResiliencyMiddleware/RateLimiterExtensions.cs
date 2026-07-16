using System.Threading.RateLimiting;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace ResiliencyMiddleware;

/// <summary>
/// Pure middleware function for IChatClient client-side rate limiting — no class, no state
/// beyond the limiter instance captured in the closure, just a delegate.
///
/// Shapes outbound calls to match the provider's own quota so the client never sends a
/// request that is guaranteed to be rejected downstream. Uses a fixed-window limiter, which
/// mirrors the evaluation-window semantics of a typical requests-per-minute provider quota.
/// </summary>
public static class RateLimiterExtensions
{
  /// <summary>
  /// Limits outbound calls to <paramref name="permitLimit"/> per <paramref name="window"/>.
  /// Rejected calls throw <see cref="RateLimitRejectedException"/> WITHOUT calling the inner
  /// client, so the provider is never contacted once the local budget is exhausted.
  /// </summary>
  public static ChatClientBuilder UseRateLimiter(
    this ChatClientBuilder builder, 
    int permitLimit, 
    TimeSpan window, 
    int queueLimit = 0,
    ILogger? logger = null)
  {
    FixedWindowRateLimiter rateLimiter = new(new FixedWindowRateLimiterOptions
    {
      PermitLimit = permitLimit,
      Window = window,
      QueueLimit = queueLimit,
      QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
      AutoReplenishment = true
    });

    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        using RateLimitLease lease = await rateLimiter.AcquireAsync(1, cancellationToken);

        if (!lease.IsAcquired)
        {
          // FixedWindowRateLimiter replenishes all-or-nothing, so the configured window itself
          // is a simple, always-correct worst-case retry-after estimate for this sample.
          TimeSpan retryAfter = window;
          int retryAfterSeconds = (int)Math.Ceiling(retryAfter.TotalSeconds);

          logger?.LogWarning(
            "[RATE LIMITER] Local budget exhausted ({PermitLimit} per {WindowSeconds}s). Retry after approximately {RetryAfterSeconds} second(s). Rejecting WITHOUT calling the provider.",
            permitLimit, window.TotalSeconds, retryAfterSeconds);

          throw new RateLimitRejectedException(
            $"Client-side rate limit exceeded: {permitLimit} requests per {window.TotalSeconds:0}s. Retry after approximately {retryAfterSeconds} second(s).",
            retryAfter);
        }

        var response = await innerClient.GetResponseAsync(messages, options, cancellationToken);

        return response;
      },
      getStreamingResponseFunc: null);
  }
}
