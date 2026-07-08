using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;
using System.ClientModel;

namespace WebApiTimeoutRetryCircuitBreaker;

/// <summary>
/// An IChatClient decorator that protects AI service calls with a Polly v8 resilience pipeline:
/// circuit breaker to fail fast when unhealthy, retry-with-backoff for transient faults, 
/// and per-attempt timeout to bound slow responses.
/// </summary>
public sealed class ResilientChatClient : IChatClient
{
  private readonly IChatClient _inner;
  private readonly ResiliencePipeline<ChatResponse> _pipeline;
  private readonly ILogger<ResilientChatClient> _logger;

  public ResilientChatClient(
    IChatClient inner,
    ResilientChatClientOptions options,
    ILoggerFactory loggerFactory)
  {
    _inner = inner;
    _logger = loggerFactory.CreateLogger<ResilientChatClient>();

    // IMPORTANT: Strategy order matters in Polly pipelines.
    // Strategies added FIRST execute OUTERMOST (intercepting calls first).
    // Order: Circuit Breaker (outermost) → Retry → Timeout (innermost per-attempt).
    //
    // This ensures:
    // - When circuit is OPEN: fails immediately with BrokenCircuitException (no retry delays).
    // - When circuit is CLOSED: transient faults trigger retry logic.
    // - Each retry attempt is bounded by the per-attempt timeout.
    ResiliencePipelineBuilder<ChatResponse> builder = new();

    // Circuit breaker FIRST (execute outermost immediately).
    // Fails fast when provider is unhealthy (>FailureRatio% failures in SamplingDuration).
    builder.AddCircuitBreaker(new CircuitBreakerStrategyOptions<ChatResponse>
    {
      ShouldHandle = new PredicateBuilder<ChatResponse>()
        .Handle<ClientResultException>(IsTransient)
        .Handle<TimeoutRejectedException>(),
      FailureRatio = options.FailureRatio,
      SamplingDuration = options.SamplingDuration,
      MinimumThroughput = options.MinimumThroughput,
      BreakDuration = options.BreakDuration,
      OnOpened = context =>
      {
        _logger.LogWarning(
          "[CIRCUIT STATE: OPEN] Circuit opened for {BreakDuration}s - too many failures detected",
          context.BreakDuration.TotalSeconds);
        return default;
      },
      OnHalfOpened = _ =>
      {
        _logger.LogWarning("[CIRCUIT STATE: HALF-OPEN] Sending one probe request to test provider health...");
        return default;
      },
      OnClosed = _ =>
      {
        _logger.LogInformation("[CIRCUIT STATE: CLOSED] Circuit closed - provider is healthy again");
        return default;
      }
    });

    if (options.MaxRetryAttempts > 0)
    {
      // Retry SECOND (executes inside circuit breaker).
      builder.AddRetry(new RetryStrategyOptions<ChatResponse>
      {
        ShouldHandle = new PredicateBuilder<ChatResponse>()
          .Handle<ClientResultException>(IsTransient)
          .Handle<TimeoutRejectedException>(),
        MaxRetryAttempts = options.MaxRetryAttempts,
        Delay = options.RetryBaseDelay,
        BackoffType = DelayBackoffType.Exponential,
        OnRetry = context =>
        {
          int attempt = context.AttemptNumber + 1;
          double delayMs = context.RetryDelay.TotalMilliseconds;

          _logger.LogWarning(
            "[RETRY] Attempt #{Attempt} scheduled. Delay: {DelayMs}ms. Reason: {ExceptionMessage}",
            attempt,
            Math.Round(delayMs, 0),
            context.Outcome.Exception?.Message ?? "Unknown");

          return default;
        }
      });
    }

    if (options.AttemptTimeout > TimeSpan.Zero)
    {
      builder.AddTimeout(new TimeoutStrategyOptions
      {
        Timeout = options.AttemptTimeout,
        OnTimeout = args =>
        {
          _logger.LogError("[TIMEOUT] Timeout fired after {Timeout}.", args.Timeout);
          return ValueTask.CompletedTask;
        }
      });
    }

    _pipeline = builder.Build();
  }

  public async Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    ChatResponse response = await _pipeline.ExecuteAsync(
      token => new ValueTask<ChatResponse>(_inner.GetResponseAsync(messages, options, token)),
      cancellationToken);
    return response;
  }

  public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
    => throw new NotSupportedException("Streaming is not supported in this sample.");

  public object? GetService(Type serviceType, object? serviceKey = null)
    => _inner.GetService(serviceType, serviceKey);

  public void Dispose() => _inner.Dispose();

  private static bool IsTransient(ClientResultException exception)
    => exception.Status == 0 // no response received
    || exception.Status == 408
    || exception.Status == 429
    || exception.Status >= 500;
}
