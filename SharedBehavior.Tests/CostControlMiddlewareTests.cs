using CostControlMiddleware;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class CostControlMiddlewareTests
{
  [Fact]
  public async Task SemanticResponseCache_LogsHybridHitsAndKeepsCachedAnswerIndependent()
  {
    DelegateChatClient provider = new(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "provider answer"))
    {
      FinishReason = ChatFinishReason.Stop
    });
    ConstantEmbeddingGenerator embeddingGenerator = new();
    SemanticCache cache = new(TimeSpan.FromMinutes(1));
    CapturingLogger logger = new();
    using IChatClient client = provider.AsBuilder()
      .UseSemanticResponseCache(embeddingGenerator, cache, similarityThreshold: 1, logger).Build();

    ChatResponse first = await client.GetResponseAsync([new(ChatRole.User, "first prompt")]);
    first.Messages[0].Contents[0] = new TextContent("changed by the caller");
    ChatResponse exact = await client.GetResponseAsync([new(ChatRole.User, "first prompt")]);
    ChatResponse semantic = await client.GetResponseAsync([new(ChatRole.User, "paraphrased prompt")]);

    Assert.Equal("provider answer", exact.Text);
    Assert.Equal("provider answer", semantic.Text);
    Assert.Equal(1, provider.CallCount);
    Assert.Equal(2, embeddingGenerator.CallCount);
    Assert.Single(logger.Messages, message => message.Contains("ITEM CACHED"));
    Assert.Contains(logger.Messages, message => message.Contains("EXACT HIT"));
    Assert.Contains(logger.Messages, message => message.Contains("SEMANTIC HIT"));
    Assert.Contains(logger.Messages, message => message.Contains("SEMANTIC MISS — no answer"));
    Assert.All(logger.Levels, level => Assert.Equal(LogLevel.Information, level));
  }

  [Fact]
  public async Task SemanticResponseCache_BelowThresholdInvokesProvider()
  {
    DelegateChatClient provider = new(call => new ChatResponse(new ChatMessage(ChatRole.Assistant, $"answer {call}"))
    {
      FinishReason = ChatFinishReason.Stop
    });
    ConstantEmbeddingGenerator embeddings = new()
    {
      GenerateVector = prompt => prompt == "first prompt" ? [1, 0] : [0.8f, 0.6f]
    };
    SemanticCache cache = new(TimeSpan.FromMinutes(1));
    using IChatClient client = provider.AsBuilder()
      .UseSemanticResponseCache(embeddings, cache, 0.9).Build();

    await client.GetResponseAsync("first prompt");
    ChatResponse different = await client.GetResponseAsync("second prompt");
    Assert.Equal("answer 2", different.Text);
    Assert.Equal(2, provider.CallCount);
    Assert.Equal(2, embeddings.CallCount);
  }

  [Fact]
  public async Task SemanticResponseCache_FailureAndCancellationDoNotPopulateCache()
  {
    using CancellationTokenSource cancellation = new();
    DelegateChatClient provider = new(call =>
    {
      if (call == 1)
      {
        throw new InvalidOperationException("provider failed");
      }
      if (call == 2)
      {
        cancellation.Cancel();
      }
      return new ChatResponse(new ChatMessage(ChatRole.Assistant, $"answer {call}")) { FinishReason = ChatFinishReason.Stop };
    });
    ConstantEmbeddingGenerator embeddings = new();
    SemanticCache cache = new(TimeSpan.FromMinutes(1));
    using IChatClient client = provider.AsBuilder()
      .UseSemanticResponseCache(embeddings, cache, 1).Build();

    await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetResponseAsync("repeat"));
    await Assert.ThrowsAnyAsync<OperationCanceledException>(
      () => client.GetResponseAsync("repeat", cancellationToken: cancellation.Token));
    ChatResponse next = await client.GetResponseAsync("repeat");
    Assert.Equal("answer 3", next.Text);
    Assert.Equal(3, provider.CallCount);
    Assert.Equal(3, embeddings.CallCount);
  }

  [Fact]
  public async Task TokenBudget_OversizedRequestDoesNotInvokeProvider()
  {
    FakeChatClient provider = new(new FakeChatClientOptions());
    IChatClient client = provider.AsBuilder()
      .UseTokenBudget(tokensPerWindow: 4, window: TimeSpan.FromMinutes(1), estimatedOutputTokens: 2)
      .Build();

    await Assert.ThrowsAsync<TokenBudgetRejectedException>(
      () => client.GetResponseAsync([new(ChatRole.User, "123456789012")]));

    Assert.Equal(0, provider.GetStats().TotalCalls);
  }

  [Fact]
  public async Task TokenBudget_ExhaustedWindowDoesNotInvokeProviderAgain()
  {
    FakeChatClient provider = new(new FakeChatClientOptions());
    IChatClient client = provider.AsBuilder()
      .UseTokenBudget(tokensPerWindow: 4, window: TimeSpan.FromMinutes(1), estimatedOutputTokens: 2)
      .Build();

    await client.GetResponseAsync([new(ChatRole.User, "12345678")]);
    await Assert.ThrowsAsync<TokenBudgetRejectedException>(
      () => client.GetResponseAsync([new(ChatRole.User, "12345678")]));

    Assert.Equal(1, provider.GetStats().TotalCalls);
  }

  private sealed class DelegateChatClient(Func<int, ChatResponse> getResponse) : IChatClient
  {
    public int CallCount { get; private set; }
    public int StreamingCallCount { get; private set; }

    public Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? chatOptions = null,
      CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      return Task.FromResult(getResponse(++CallCount));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? chatOptions = null,
      [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
      await Task.CompletedTask;
      cancellationToken.ThrowIfCancellationRequested();
      StreamingCallCount++;
      yield break;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
  }

  private sealed class ConstantEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
  {
    public int CallCount { get; private set; }
    public Func<string, float[]> GenerateVector { get; init; } = _ => [1, 0];

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
      IEnumerable<string> values,
      EmbeddingGenerationOptions? options = null,
      CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      CallCount++;
      GeneratedEmbeddings<Embedding<float>> embeddings =
      [
        .. values.Select(value => new Embedding<float>(GenerateVector(value)))
      ];

      return Task.FromResult(embeddings);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
      serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
  }

  private sealed class CapturingLogger : ILogger
  {
    public List<string> Messages { get; } = [];
    public List<LogLevel> Levels { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
      LogLevel logLevel,
      EventId eventId,
      TState state,
      Exception? exception,
      Func<TState, Exception?, string> formatter)
    {
      Levels.Add(logLevel);
      Messages.Add(formatter(state, exception));
    }
  }

}
