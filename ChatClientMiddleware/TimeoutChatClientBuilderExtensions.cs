using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace ChatClientMiddleware;

/// <summary>
/// Pure middleware function for IChatClient timeout — no class, no state, just a delegate.
///
/// Pattern: Use(Func&lt;messages, options, innerClient, ct, Task&lt;ChatResponse&gt;&gt;, null)
///
/// Registered directly via .AsBuilder().Use(builder.UseTimeout(...)), the same
/// composition style as ChatClientResponses.EnforceTokenBudget.
/// </summary>
public static class TimeoutChatClientBuilderExtensions
{
  /// <summary>
  /// Bounds each individual primary-provider call to <paramref name="timeout"/>.
  /// Converts a timeout-triggered cancellation into a <see cref="TimeoutException"/> so
  /// callers (and any downstream resilience strategies) can distinguish it from caller-initiated
  /// cancellation, which continues to surface as <see cref="OperationCanceledException"/>.
  /// </summary>
  public static ChatClientBuilder UseTimeout(
    this ChatClientBuilder builder, TimeSpan timeout, ILogger? logger = null) =>
    builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        using CancellationTokenSource cts = CancellationTokenSource
          .CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        try
        {
          return await innerClient.GetResponseAsync(messages, options, cts.Token);
        }
        // if the cancellation was triggered by the timeout, throw a TimeoutException instead of OperationCanceledException
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
          logger?.LogError("[TIMEOUT] Timeout fired after {Timeout}.", timeout);
          throw new TimeoutException($"The request timed out after {timeout}.");
        }
      },
      getStreamingResponseFunc: null);
}
