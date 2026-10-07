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
          logger?.LogWarning("[API TOKEN BUDGET] REJECTED — {EstimatedTokens} > {TokensPerWindow}",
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
            $"{estimatedOutputTokens} output) exceeds the remaining API budget ({remainingTokens}/{tokensPerWindow}). Provider skipped.";

          logger?.LogWarning("[API TOKEN BUDGET] REJECTED — {EstimatedTokens}; {RemainingTokens}/{TokensPerWindow} remain",
            estimatedTokens, remainingTokens, tokensPerWindow);
          throw new TokenBudgetRejectedException(message);
        }

        logger?.LogInformation(
          "[API TOKEN BUDGET] ADMITTED — {EstimatedTokens}; {RemainingTokens}/{TokensPerWindow} remain",
          estimatedTokens,
          remainingTokens,
          tokensPerWindow);

        return await innerClient.GetResponseAsync(messageList, options, cancellationToken);
      },
      getStreamingResponseFunc: null);
  }
}
