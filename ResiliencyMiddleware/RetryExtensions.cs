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
  /// Adds exponential retry handling for transient provider errors and rejected timeouts.
  /// </summary>
  /// <remarks>Retries apply to non-streaming responses. Streaming responses are not configured by this
  /// method.</remarks>
  /// <param name="builder">The chat client builder to configure.</param>
  /// <param name="maxRetryAttempts">The maximum number of retry attempts.</param>
  /// <param name="retryBaseDelay">The base delay between retry attempts.</param>
  /// <param name="logger">The logger used to record retry attempts and exhausted retries, or <c>null</c> to disable logging.</param>
  /// <returns>The chat client builder with retry handling configured.</returns>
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
