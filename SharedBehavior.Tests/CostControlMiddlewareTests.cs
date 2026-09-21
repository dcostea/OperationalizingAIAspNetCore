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
      FinishReason = ChatFinishReason.Stop,
      Usage = new() { InputTokenCount = 11, OutputTokenCount = 7 }
    });
    ConstantEmbeddingGenerator embeddingGenerator = new();
    SemanticCache cache = new(TimeSpan.FromMinutes(1));
    CapturingLogger logger = new();
    using IChatClient client = provider.AsBuilder()
      .UseSemanticResponseCache(embeddingGenerator, cache, similarityThreshold: 1, logger).Build();

    ChatResponse first = await client.GetResponseAsync([new(ChatRole.User, "first prompt")], cancellationToken: TestContext.Current.CancellationToken);
    first.Messages[0].Contents[0] = new TextContent("changed by the caller");
    ChatResponse exact = await client.GetResponseAsync([new(ChatRole.User, "first prompt")], cancellationToken: TestContext.Current.CancellationToken);
    ChatResponse semantic = await client.GetResponseAsync([new(ChatRole.User, "paraphrased prompt")], cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal("provider answer", exact.Text);
    Assert.Equal("provider answer", semantic.Text);
    Assert.Equal(ChatFinishReason.Stop, exact.FinishReason);
    Assert.Equal(ChatFinishReason.Stop, semantic.FinishReason);
    Assert.NotSame(exact, semantic);
    Assert.Equal(11, first.Usage!.InputTokenCount);
    Assert.Equal(7, first.Usage.OutputTokenCount);
    Assert.Null(exact.Usage);
    Assert.Null(semantic.Usage);
    Assert.Equal(1, provider.CallCount);
    Assert.Equal(2, embeddingGenerator.CallCount);
    Assert.Equal(new[]
    {
      "[SEMANTIC RESPONSE CACHE] EXACT MISS — generating embedding.",
      "[SEMANTIC RESPONSE CACHE] SEMANTIC MISS — best none, threshold 1.000; calling chat client.",
      "[SEMANTIC RESPONSE CACHE] ITEM CACHED — expires in 00:01:00.",
      "[SEMANTIC RESPONSE CACHE] EXACT HIT — embedding and chat skipped.",
      "[SEMANTIC RESPONSE CACHE] EXACT MISS — generating embedding.",
      "[SEMANTIC RESPONSE CACHE] THRESHOLD MATCH — similarity 1.000 >= 1.000; chat skipped."
    }, logger.Messages);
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
    CapturingLogger logger = new();
    using IChatClient client = provider.AsBuilder()
      .UseSemanticResponseCache(embeddings, cache, 0.9, logger).Build();

    await client.GetResponseAsync("first prompt", cancellationToken: TestContext.Current.CancellationToken);
    ChatResponse different = await client.GetResponseAsync("second prompt", cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal("answer 2", different.Text);
    Assert.Equal(2, provider.CallCount);
    Assert.Equal(2, embeddings.CallCount);
    Assert.Contains("[SEMANTIC RESPONSE CACHE] SEMANTIC MISS — best 0.800, threshold 0.900; calling chat client.", logger.Messages);
    Assert.DoesNotContain(logger.Messages, message => message.Contains("THRESHOLD MATCH"));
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

    await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetResponseAsync("repeat", cancellationToken: TestContext.Current.CancellationToken));
    await Assert.ThrowsAnyAsync<OperationCanceledException>(
      () => client.GetResponseAsync("repeat", cancellationToken: cancellation.Token));
    ChatResponse next = await client.GetResponseAsync("repeat", cancellationToken: TestContext.Current.CancellationToken);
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
      () => client.GetResponseAsync([new(ChatRole.User, "123456789012")], cancellationToken: TestContext.Current.CancellationToken));

    Assert.Equal(0, provider.GetStats().TotalCalls);
  }

  [Fact]
  public async Task TokenBudget_ExhaustedWindowDoesNotInvokeProviderAgain()
  {
    FakeChatClient provider = new(new FakeChatClientOptions());
    IChatClient client = provider.AsBuilder()
      .UseTokenBudget(tokensPerWindow: 4, window: TimeSpan.FromMinutes(1), estimatedOutputTokens: 2)
      .Build();

    await client.GetResponseAsync([new(ChatRole.User, "12345678")], cancellationToken: TestContext.Current.CancellationToken);
    await Assert.ThrowsAsync<TokenBudgetRejectedException>(
      () => client.GetResponseAsync([new(ChatRole.User, "12345678")], cancellationToken: TestContext.Current.CancellationToken));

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
