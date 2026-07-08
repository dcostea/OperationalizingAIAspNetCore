using Microsoft.Extensions.AI;
using Polly;
using Polly.Timeout;

namespace WebApiTimeout;

// Wraps an inner IChatClient with a single Polly strategy: per-attempt timeout.
// When the provider takes longer than AttemptTimeout the pipeline throws
// TimeoutRejectedException, which Program.cs catches and converts to 504.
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

    builder.AddTimeout(new TimeoutStrategyOptions
    {
      Timeout = options.AttemptTimeout,
      OnTimeout = args =>
      {
        _logger.LogError("[TIMEOUT] Timeout fired after {Timeout}.", args.Timeout);
        return ValueTask.CompletedTask;
      }
    });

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
}
