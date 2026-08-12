using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Timeout;

namespace ResiliencyMiddleware;

/// <summary>
/// The pipeline is built ONCE when UseTimeout is called and captured by the middleware
/// closure, so every request flows through the same strategy instance.
/// </summary>
public static class TimeoutExtensions
{
  /// <summary>
  /// Bounds each individual primary-provider call to <paramref name="timeout"/> using
  /// Polly's timeout strategy. When the timeout fires, the pipeline throws
  /// <see cref="TimeoutRejectedException"/>, which downstream resilience middleware
  /// (retry, circuit breaker, fallback) can distinguish from caller-initiated
  /// cancellation, which continues to surface as <see cref="OperationCanceledException"/>.
  /// Polly makes that distinction natively — no manual CancellationTokenSource plumbing.
  /// Streaming calls are batch-backed and do not yield updates until the full response completes.
  /// </summary>
  public static ChatClientBuilder UseTimeout(
    this ChatClientBuilder builder, 
    TimeSpan timeout, 
    ILogger? logger = null)
  {
    string timeoutMessage = $"Provider attempt timed out after {timeout.TotalSeconds:0.###} s.";
    ResiliencePipeline<ChatResponse> pipeline = new ResiliencePipelineBuilder<ChatResponse>()
      .AddTimeout(new TimeoutStrategyOptions
      {
        Timeout = timeout,
        OnTimeout = args =>
        {
          logger?.LogWarning(
            "[TIMEOUT] [504 Gateway Timeout] {Message}",
            timeoutMessage);
          return ValueTask.CompletedTask;
        }
      })
      .Build();

    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        try
        {
          ChatResponse response = await pipeline.ExecuteAsync(
            async token => await innerClient.GetResponseAsync(messages, options, token),
            cancellationToken);

          return response;
        }
        catch (TimeoutRejectedException exception)
        {
          throw new TimeoutRejectedException(timeoutMessage, exception);
        }
      },
      getStreamingResponseFunc: null);
  }
}
