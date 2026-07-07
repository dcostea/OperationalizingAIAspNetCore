using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace ChatClientMiddleware;

/// <summary>
/// Pure middleware function for IChatClient retry — no class, no state, just a delegate.
/// </summary>
public static class RetryChatClientBuilderExtensions
{
  /// <summary>
  /// Retries transient faults with exponential back-off, up to <paramref name="maxRetryAttempts"/> times.
  /// </summary>
  public static ChatClientBuilder UseRetry(
    this ChatClientBuilder builder, int maxRetryAttempts, TimeSpan retryBaseDelay, ILogger? logger = null) =>
    builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        int attempt = 0;
        while (true)
        {
          try
          {
            return await innerClient.GetResponseAsync(messages, options, cancellationToken);
          }
          catch (Exception ex) when (
            TransientFaultClassifier.IsTransient(ex) &&
            attempt < maxRetryAttempts &&
            !cancellationToken.IsCancellationRequested)
          {
            attempt++;
            TimeSpan delay = TimeSpan
              .FromMilliseconds(retryBaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));
            logger?.LogWarning(
              "[RETRY] Attempt #{Attempt} scheduled. Delay: {DelayMs}ms. Reason: {ExceptionMessage}",
              attempt, Math.Round(delay.TotalMilliseconds), ex.Message);
            await Task.Delay(delay, cancellationToken);
          }
        }
      },
      getStreamingResponseFunc: null);
}
