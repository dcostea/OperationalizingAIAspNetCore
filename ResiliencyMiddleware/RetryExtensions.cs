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
  /// Streaming calls are batch-backed and do not yield updates until the full response completes.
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
          string failureLabel = args.Outcome.Exception switch
          {
            ClientResultException exception => GetStatusLabel(exception.Status),
            TimeoutRejectedException => "504 Gateway Timeout",
            _ => "Provider Error"
          };

          logger?.LogWarning(
            "[RETRY] [{FailureLabel}] Scheduling retry #{RetryNumber} in {DelayMs} ms — {ExceptionMessage}",
            failureLabel,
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
        IReadOnlyList<ChatMessage> messageList = [.. messages];
        try
        {
          ChatResponse response = await pipeline.ExecuteAsync(
            async token => await innerClient.GetResponseAsync(messageList, options, token),
            cancellationToken);

          return response;
        }
        catch (ClientResultException exception) when (TransientFaultClassifier.IsTransient(exception))
        {
          logger?.LogError(
            "[PRIMARY RETRIES EXHAUSTED] [{Cause}] {Message}",
            GetStatusLabel(exception.Status), exception.Message);
          throw;
        }
        catch (TimeoutRejectedException exception)
        {
          logger?.LogError(
            "[PRIMARY RETRIES EXHAUSTED] [504 Gateway Timeout] {Message}",
            exception.Message);
          throw;
        }
      },
      getStreamingResponseFunc: null);
  }

  private static string GetStatusLabel(int status) => status switch
  {
    408 => "408 Request Timeout",
    429 => "429 Too Many Requests",
    500 => "500 Internal Server Error",
    502 => "502 Bad Gateway",
    503 => "503 Service Unavailable",
    504 => "504 Gateway Timeout",
    _ when status > 0 => status.ToString(),
    _ => "No Provider Response"
  };
}
