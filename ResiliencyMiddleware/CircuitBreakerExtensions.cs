using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;
using System.ClientModel;

namespace ResiliencyMiddleware;

/// <summary>
/// Provides an extension method for adding a circuit-breaker policy to a chat client pipeline.
/// </summary>
/// <remarks>The policy handles transient client errors and rejected timeouts for non-streaming responses. When
/// the circuit is open, provider calls are paused and a <see cref="BrokenCircuitException"/> is thrown.</remarks>
public static class CircuitBreakerExtensions
{
  /// <summary>
  /// Adds a circuit-breaker policy to the chat client pipeline.
  /// </summary>
  /// <remarks>The policy handles transient client errors and rejected timeouts. Streaming responses are not
  /// wrapped by this policy.</remarks>
  /// <param name="builder">The chat client builder to configure.</param>
  /// <param name="failureRatio">The failure ratio that opens the circuit.</param>
  /// <param name="samplingDuration">The duration of the failure sampling window.</param>
  /// <param name="minimumThroughput">The minimum number of calls in the sampling window before the failure ratio is evaluated.</param>
  /// <param name="breakDuration">The duration the circuit remains open before a health probe is allowed.</param>
  /// <param name="logger">The optional logger for circuit state changes and rejected calls.</param>
  /// <returns>The chat client builder with the circuit-breaker policy added.</returns>
  /// <exception cref="BrokenCircuitException">The circuit is open and provider calls are paused.</exception>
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
            "[CIRCUIT OPEN] Failure threshold exceeded — retry in {BreakDurationSeconds} s.",
            args.BreakDuration.TotalSeconds);
          return ValueTask.CompletedTask;
        },
        OnHalfOpened = _ =>
        {
          logger?.LogWarning(
            "[CIRCUIT HALF-OPEN] Testing provider health with one probe.");
          return ValueTask.CompletedTask;
        },
        OnClosed = _ =>
        {
          logger?.LogInformation(
            "[CIRCUIT CLOSE] Probe succeeded — provider calls resumed.");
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
        catch (BrokenCircuitException exception)
        {
          const string rejectionMessage = "Circuit open: provider calls are paused. Retry later.";
          logger?.LogWarning(
            "[CIRCUIT OPEN] [503 Service Unavailable] {Message}",
            rejectionMessage);
          throw new BrokenCircuitException(rejectionMessage, exception);
        }
      },
      getStreamingResponseFunc: null);
  }
}
