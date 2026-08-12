using System.Threading.RateLimiting;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace ResiliencyMiddleware;

/// <summary>
/// Pure middleware function for IChatClient chat-token admission control — no class,
/// no state beyond the limiter instance captured in the closure, just a delegate.
///
/// Providers often meter tokens per minute, not just requests per minute. This middleware
/// estimates the token cost of each call BEFORE it reaches the provider and rejects locally
/// once the per-window token budget is spent, so a handful of large prompts cannot silently
/// exhaust a chat quota that request-count limiting alone would never notice. Embedding and
/// other model calls are outside this middleware's budget.
///
/// It uses the same fixed-window primitive as request-rate limiting, but each call acquires
/// its estimated token cost instead of one permit. Larger prompts therefore consume more of
/// the window than smaller prompts.
/// </summary>
public static class TokenBudgetExtensions
{
  /// <summary>
  /// Limits outbound calls to <paramref name="tokensPerWindow"/> estimated tokens per
  /// <paramref name="window"/>. Each call's cost is estimated as
  /// (prompt characters / 4) + <paramref name="maxOutputTokens"/>.
  ///
  /// Rejected calls throw <see cref="RateLimitRejectedException"/> WITHOUT calling the inner
  /// client. A single request whose estimate exceeds the ENTIRE budget is rejected immediately,
  /// before ever touching the limiter, since it could never fit even a freshly reset window.
  /// </summary>
  public static ChatClientBuilder UseTokenBudget(
    this ChatClientBuilder builder,
    int tokensPerWindow,
    TimeSpan window,
    int maxOutputTokens,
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
        IReadOnlyList<ChatMessage> messageList = [.. messages];
        long estimatedTokens = NaiveEstimateTokens(messageList) + maxOutputTokens;

        if (estimatedTokens > tokensPerWindow || estimatedTokens > int.MaxValue)
        {
          string rejectionMessage =
            $"Token estimate {estimatedTokens} exceeds the {tokensPerWindow}-token window budget.";

          logger?.LogWarning(
            "[CHAT TOKEN BUDGET] [429 Too Many Requests] {Message}",
            rejectionMessage);

          throw new RateLimitRejectedException(rejectionMessage);
        }

        using RateLimitLease lease = await rateLimiter.AcquireAsync((int)estimatedTokens, cancellationToken);

        if (!lease.IsAcquired)
        {
          TimeSpan retryAfter = lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfterMetadata)
            ? retryAfterMetadata
            : window;
          int retryAfterSeconds = (int)Math.Ceiling(retryAfter.TotalSeconds);
          string rejectionMessage =
            $"Chat-token budget exhausted: {estimatedTokens} estimated, {tokensPerWindow} per {window.TotalSeconds:0} s. Retry in ~{retryAfterSeconds} s.";

          logger?.LogWarning(
            "[CHAT TOKEN BUDGET] [429 Too Many Requests] {Message}",
            rejectionMessage);

          throw new RateLimitRejectedException(rejectionMessage, retryAfter);
        }

        ChatResponse response = await innerClient.GetResponseAsync(messageList, options, cancellationToken);

        return response;
      },
      getStreamingResponseFunc: null);
  }

  private static long NaiveEstimateTokens(IEnumerable<ChatMessage> messages) =>
    messages.Sum(message => string.IsNullOrWhiteSpace(message.Text) ? 0L : Math.Max(1L, message.Text.Length / 4L));
}
