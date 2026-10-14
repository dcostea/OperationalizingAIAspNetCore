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

        if (estimatedTokens > tokensPerWindow)
        {
          string message =
            $"Estimated demand {estimatedTokens} tokens ({estimatedInputTokens} input + " +
            $"{estimatedOutputTokens} output) exceeds the {tokensPerWindow}-token API budget. Provider skipped.";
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
            $"Estimated demand {estimatedTokens} tokens ({estimatedInputTokens} input + " +
            $"{estimatedOutputTokens} output) exceeds the remaining API budget; only " +
            $"{remainingTokens} of {tokensPerWindow} remain. Provider skipped.";

          logger?.LogWarning("[TOKEN BUDGET] REJECTED — estimate {EstimatedTokens}, remaining {RemainingTokens}/{TokensPerWindow}; provider skipped",
            estimatedTokens, remainingTokens, tokensPerWindow);
          throw new TokenBudgetRejectedException(message);
        }

        logger?.LogInformation(
          "[TOKEN BUDGET] ADMITTED — estimate {EstimatedTokens} ({EstimatedInputTokens} input + {EstimatedOutputTokens} output); remaining {RemainingTokens}/{TokensPerWindow}; window {WindowSeconds}s",
          estimatedTokens,
          estimatedInputTokens,
          estimatedOutputTokens,
          remainingTokens,
          tokensPerWindow,
          window.TotalSeconds);

        return await innerClient.GetResponseAsync(messageList, options, cancellationToken);
      },
      getStreamingResponseFunc: null);
  }
}
