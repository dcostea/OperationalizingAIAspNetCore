using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;
using System.ClientModel;

namespace ResiliencyMiddleware;

/// <summary>
/// The pipeline is built ONCE when UseCircuitBreaker is called and captured by the
/// middleware closure. That single instance is what holds the breaker state
/// (Closed → Open → Half-Open) across requests — rebuilding the pipeline per call
/// would reset the circuit every time.
///
/// While the circuit is OPEN the pipeline throws <see cref="BrokenCircuitException"/>
/// without invoking the inner client (fail-fast).
/// </summary>
public static class CircuitBreakerExtensions
{
  /// <summary>
  /// Fails fast when the provider is unhealthy: opens the circuit for
  /// <paramref name="breakDuration"/> when at least <paramref name="failureRatio"/> of the
  /// calls within <paramref name="samplingDuration"/> failed (with a minimum of
  /// <paramref name="minimumThroughput"/> calls observed before the ratio is evaluated).
  /// Transient <see cref="ClientResultException"/> and <see cref="TimeoutRejectedException"/>
  /// count toward the failure ratio.
  /// </summary>
  public static ChatClientBuilder UseCircuitBreaker(
    this ChatClientBuilder builder,
    double failureRatio,
    TimeSpan samplingDuration,
    int minimumThroughput,
    TimeSpan breakDuration,
    ILogger? logger = null)
  {
    ResiliencePipeline<ChatResponse> pipeline = new ResiliencePipelineBuilder<ChatResponse>()
      .AddCircuitBreaker(new CircuitBreakerStrategyOptions<ChatResponse>
      {
        ShouldHandle = new PredicateBuilder<ChatResponse>()
          .Handle<ClientResultException>(TransientFaultClassifier.IsTransient)
          .Handle<TimeoutRejectedException>(),
        FailureRatio = failureRatio,
        SamplingDuration = samplingDuration,
        MinimumThroughput = minimumThroughput,
        BreakDuration = breakDuration,
        OnOpened = args =>
        {
          logger?.LogWarning(
            "[CIRCUIT STATE: OPEN] Circuit opened for {BreakDuration}s — too many failures detected",
            args.BreakDuration.TotalSeconds);
          return ValueTask.CompletedTask;
        },
        OnHalfOpened = _ =>
        {
          logger?.LogWarning("[CIRCUIT STATE: HALF-OPEN] Sending one probe request to test provider health...");
          return ValueTask.CompletedTask;
        },
        OnClosed = _ =>
        {
          logger?.LogInformation("[CIRCUIT STATE: CLOSED] Circuit closed — provider is healthy again");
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
