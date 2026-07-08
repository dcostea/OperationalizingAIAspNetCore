using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;
using Polly.Timeout;
using System.ClientModel;

namespace WebApiTimeoutRetry;

// Wraps an inner IChatClient with two Polly strategies: Retry (outermost) + Timeout (innermost).
// Pipeline execution order on a call:
//   1. Retry evaluates whether a failure should trigger another attempt.
//   2. Timeout aborts the individual attempt if it exceeds AttemptTimeout.
//   3. When a timeout fires, Retry can initiate a fresh attempt.
// No circuit breaker here — that is covered in the next sample: WebApiTimeoutRetryCircuitBreaker.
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

    ResiliencePipelineBuilder<ChatResponse> builder = new();

    if (options.MaxRetryAttempts > 0)
    {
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
