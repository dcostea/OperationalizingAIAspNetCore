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

        // Estimated input tokens: 1 token per 4 characters, with a minimum of 1 token per message.
        var estimatedInputTokens = messageList.Sum(message => string.IsNullOrWhiteSpace(message.Text) 
          ? 0L 
          : Math.Max(1L, message.Text.Length / 4L));

        long estimatedTokens = estimatedInputTokens + estimatedOutputTokens;

        if (estimatedTokens > tokensPerWindow)
        {
          string message =
            $"Token estimate {estimatedTokens} exceeds the {tokensPerWindow}-token window budget.";
          logger?.LogWarning("[TOKEN BUDGET] [429 Too Many Requests] {Message}", message);
          throw new TokenBudgetRejectedException(message);
        }

        // Attempt to acquire a lease for the estimated tokens.
        // This will block if the token budget has been exhausted for the current window.
        using RateLimitLease lease = await rateLimiter.AcquireAsync((int)estimatedTokens, cancellationToken);

        // If the lease is not acquired, it means the token budget has been exhausted for the current window.
        if (!lease.IsAcquired)
        {
          string message =
            $"Token budget exhausted: {estimatedTokens} estimated, {tokensPerWindow} per {window.TotalSeconds:0} s.";

          logger?.LogWarning("[TOKEN BUDGET] [429 Too Many Requests] {Message}", message);
          throw new TokenBudgetRejectedException(message);
        }

        logger?.LogInformation(
          "[TOKEN BUDGET] ADMITTED — reserved {EstimatedTokens} estimated tokens (including {EstimatedOutputTokens} estimated output); window budget {TokensPerWindow}",
          estimatedTokens,
          estimatedOutputTokens,
          tokensPerWindow);

        return await innerClient.GetResponseAsync(messageList, options, cancellationToken);
      },
      getStreamingResponseFunc: null);
  }
}
