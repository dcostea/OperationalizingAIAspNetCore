using System.Threading.RateLimiting;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace ResiliencyMiddleware;

/// <summary>
/// Pure middleware function for IChatClient token-budget admission control — no class,
/// no state beyond the limiter instance captured in the closure, just a delegate.
///
/// Providers often meter tokens per minute, not just requests per minute. This middleware
/// estimates the token cost of each call BEFORE it reaches the provider and rejects locally
/// once the per-window token budget is spent, so a handful of large prompts cannot silently
/// exhaust a quota that request-count limiting alone would never notice.
/// </summary>
public static class TokenBudgetExtensions
{
  /// <summary>
  /// Limits outbound calls to <paramref name="tokensPerWindow"/> estimated tokens per
  /// <paramref name="window"/>. Each call's cost is estimated as
  /// (prompt characters / 4) + <paramref name="reservedOutputTokens"/> — the output size
  /// is unknown until the provider responds, so a fixed reservation acts as a safety margin.
  ///
  /// Rejected calls throw <see cref="RateLimitRejectedException"/> WITHOUT calling the inner
  /// client. A single request whose estimate exceeds the ENTIRE budget is rejected immediately,
  /// before ever touching the limiter, since it could never fit even a freshly reset window.
  /// </summary>
  public static ChatClientBuilder UseTokenBudget(
    this ChatClientBuilder builder,
    int tokensPerWindow,
    TimeSpan window,
    int reservedOutputTokens,
    int queueLimit = 0,
    ILogger? logger = null)
  {
    FixedWindowRateLimiter rateLimiter = new(new FixedWindowRateLimiterOptions
    {
      PermitLimit = tokensPerWindow,
      Window = window,
      QueueLimit = queueLimit,
      QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
      AutoReplenishment = true
    });

    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        int estimatedTokens = NaiveEstimateTokens(messages) + reservedOutputTokens;

        if (estimatedTokens > tokensPerWindow)
        {
          logger?.LogWarning(
            "[TOKEN BUDGET] Request needs an estimated {EstimatedTokens} tokens, which exceeds the entire {TokensPerWindow}-token budget. Rejecting WITHOUT calling the provider.",
            estimatedTokens, tokensPerWindow);

          throw new RateLimitRejectedException(
            $"Estimated {estimatedTokens} tokens exceeds the entire per-window budget of {tokensPerWindow} tokens. This request could never fit, even in a freshly reset window.");
        }

        using RateLimitLease lease = await rateLimiter.AcquireAsync(estimatedTokens, cancellationToken);

        if (!lease.IsAcquired)
        {
          // FixedWindowRateLimiter replenishes all-or-nothing, so the configured window itself
          // is a simple, always-correct worst-case retry-after estimate for this sample.
          TimeSpan retryAfter = window;
          int retryAfterSeconds = (int)Math.Ceiling(retryAfter.TotalSeconds);

          logger?.LogWarning(
            "[TOKEN BUDGET] Local budget exhausted: request needs an estimated {EstimatedTokens} tokens out of {TokensPerWindow} per {WindowSeconds}s. Retry after approximately {RetryAfterSeconds} second(s). Rejecting WITHOUT calling the provider.",
            estimatedTokens, tokensPerWindow, window.TotalSeconds, retryAfterSeconds);

          throw new RateLimitRejectedException(
            $"Client-side token budget exceeded: estimated {estimatedTokens} tokens but the current {window.TotalSeconds:0}-second budget of {tokensPerWindow} tokens is exhausted. Retry after approximately {retryAfterSeconds} second(s).",
            retryAfter);
        }

        var response = await innerClient.GetResponseAsync(messages, options, cancellationToken);

        return response;
      },
      getStreamingResponseFunc: null);
  }

  private static int NaiveEstimateTokens(IEnumerable<ChatMessage> messages) =>
    messages.Sum(message => string.IsNullOrWhiteSpace(message.Text) ? 0 : Math.Max(1, message.Text.Length / 4));
}
