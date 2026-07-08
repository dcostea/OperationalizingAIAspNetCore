using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Timeout;

namespace HybridChatClientMiddleware;

/// <summary>
/// Pure middleware function for IChatClient timeout — no custom client class, just a
/// delegate that runs the inner call through a single-strategy Polly pipeline.
///
/// Pattern: Use(Func&lt;messages, options, innerClient, ct, Task&lt;ChatResponse&gt;&gt;, null)
///
/// The pipeline is built ONCE when UseTimeout is called and captured by the middleware
/// closure, so every request flows through the same strategy instance.
/// </summary>
public static class TimeoutChatClientBuilderExtensions
{
  /// <summary>
  /// Bounds each individual primary-provider call to <paramref name="timeout"/> using
  /// Polly's timeout strategy. When the timeout fires, the pipeline throws
  /// <see cref="TimeoutRejectedException"/>, which downstream resilience middleware
  /// (retry, circuit breaker, fallback) can distinguish from caller-initiated
  /// cancellation, which continues to surface as <see cref="OperationCanceledException"/>.
  /// Polly makes that distinction natively — no manual CancellationTokenSource plumbing.
  /// </summary>
  public static ChatClientBuilder UseTimeout(
    this ChatClientBuilder builder, TimeSpan timeout, ILogger? logger = null)
  {
    ResiliencePipeline<ChatResponse> pipeline = new ResiliencePipelineBuilder<ChatResponse>()
      .AddTimeout(new TimeoutStrategyOptions
      {
        Timeout = timeout,
        OnTimeout = args =>
        {
          logger?.LogError("[TIMEOUT] Timeout fired after {Timeout}.", args.Timeout);
          return ValueTask.CompletedTask;
        }
      })
      .Build();

    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
        await pipeline.ExecuteAsync(
          token => new ValueTask<ChatResponse>(innerClient.GetResponseAsync(messages, options, token)),
          cancellationToken),
      getStreamingResponseFunc: null);
  }
}
