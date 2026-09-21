using System.Threading.RateLimiting;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace CostControlMiddleware;

public static class TokenBudgetExtensions
{
  public static ChatClientBuilder UseTokenBudget(
    this ChatClientBuilder builder,
    int tokensPerWindow,
    TimeSpan window,
    int estimatedOutputTokens,
    ILogger? logger = null)
  {
    FixedWindowRateLimiter rateLimiter = new(new FixedWindowRateLimiterOptions
    {
      PermitLimit = tokensPerWindow,
      Window = window,
      AutoReplenishment = true
    });

    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        List<ChatMessage> messageList = [.. messages];

        // Text-only estimate: blank messages cost zero; other messages cost at least one token.
        var estimatedInputTokens = messageList.Sum(message => string.IsNullOrWhiteSpace(message.Text) 
          ? 0L 
          : Math.Max(1L, message.Text.Length / 4L));

        long estimatedTokens = estimatedInputTokens + estimatedOutputTokens;
        double windowSeconds = window.TotalSeconds;

        if (estimatedTokens > tokensPerWindow)
        {
          string message =
            $"Request needs {estimatedTokens} estimated tokens ({estimatedInputTokens} input + " +
            $"{estimatedOutputTokens} output), exceeding the entire {tokensPerWindow}-token budget for each " +
            $"{windowSeconds:0}-second window. The provider was not called; waiting for a reset cannot make this request fit.";
          logger?.LogWarning("[TOKEN BUDGET] REJECTED — estimate {EstimatedTokens} > window budget {TokensPerWindow}; provider skipped",
            estimatedTokens, tokensPerWindow);
          throw new TokenBudgetRejectedException(message);
        }

        // No queue: reject immediately when the estimate cannot fit.
        using RateLimitLease lease = await rateLimiter.AcquireAsync((int)estimatedTokens, cancellationToken);
        long remainingTokens = rateLimiter.GetStatistics()!.CurrentAvailablePermits;

        if (!lease.IsAcquired)
        {
          string message =
            $"Request needs {estimatedTokens} estimated tokens ({estimatedInputTokens} input + " +
            $"{estimatedOutputTokens} output), but only {remainingTokens} of {tokensPerWindow} remain in the current " +
            $"{windowSeconds:0}-second window. The provider was not called; permits replenish when the window resets.";

          logger?.LogWarning("[TOKEN BUDGET] REJECTED — estimate {EstimatedTokens}, remaining {RemainingTokens}/{TokensPerWindow}; provider skipped",
            estimatedTokens, remainingTokens, tokensPerWindow);
          throw new TokenBudgetRejectedException(message);
        }

        logger?.LogInformation(
          "[TOKEN BUDGET] ADMITTED — estimate {EstimatedTokens} ({EstimatedInputTokens} input + {EstimatedOutputTokens} output); remaining {RemainingTokens}/{TokensPerWindow}; window {WindowSeconds:0}s",
          estimatedTokens,
          estimatedInputTokens,
          estimatedOutputTokens,
          remainingTokens,
          tokensPerWindow,
          windowSeconds);

        return await innerClient.GetResponseAsync(messageList, options, cancellationToken);
      },
      getStreamingResponseFunc: null);
  }
}
