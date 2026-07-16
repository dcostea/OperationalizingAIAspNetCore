using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;
using Polly.Timeout;
using System.ClientModel;

namespace ResiliencyMiddleware;

/// <summary>
/// Pure middleware function for IChatClient retry — Polly's retry strategy in a
/// single-strategy pipeline, built once and captured by the middleware closure.
/// </summary>
public static class RetryExtensions
{
  /// <summary>
  /// Retries transient faults with exponential back-off, up to
  /// <paramref name="maxRetryAttempts"/> times. Handles transient
  /// <see cref="ClientResultException"/> from the provider and
  /// <see cref="TimeoutRejectedException"/> thrown by the inner UseTimeout layer,
  /// so every retried attempt stays individually time-boxed.
  /// </summary>
  public static ChatClientBuilder UseRetry(
    this ChatClientBuilder builder, 
    int maxRetryAttempts, 
    TimeSpan retryBaseDelay,
    ILogger? logger = null)
  {
    ResiliencePipeline<ChatResponse> pipeline = new ResiliencePipelineBuilder<ChatResponse>()
      .AddRetry(new RetryStrategyOptions<ChatResponse>
      {
        ShouldHandle = new PredicateBuilder<ChatResponse>()
          .Handle<ClientResultException>(TransientFaultClassifier.IsTransient)
          .Handle<TimeoutRejectedException>(),
        MaxRetryAttempts = maxRetryAttempts,
        Delay = retryBaseDelay,
        BackoffType = DelayBackoffType.Exponential,
        OnRetry = args =>
        {
          logger?.LogWarning(
            "[RETRY] Attempt #{Attempt} scheduled. Delay: {DelayMs}ms. Reason: {ExceptionMessage}",
            args.AttemptNumber + 1,
            Math.Round(args.RetryDelay.TotalMilliseconds, 0),
            args.Outcome.Exception?.Message ?? "Unknown");
          return ValueTask.CompletedTask;
        }
      })
      .Build();

    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        ChatResponse response = await pipeline.ExecuteAsync(
          async token => await innerClient.GetResponseAsync(messages, options, token),
          cancellationToken);

        return response;
      },
      getStreamingResponseFunc: null);
  }
}
