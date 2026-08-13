using FakeChatClientTool;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using ResiliencyMiddleware;
using Polly.CircuitBreaker;
using Polly.Timeout;
using System.ClientModel;
using System.Runtime.CompilerServices;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class ResiliencyMiddlewareTests
{
  [Fact]
  public async Task Retry_LogUsesCoherentPlainTextMessage()
  {
    CapturingLogger logger = new();
    DelegateChatClient provider = new(callCount =>
      callCount == 1
        ? throw new TestClientResultException("[Primary provider] Provider call 1 failed — scenario: CYCLIC SERVER ERROR.", 500)
        : new ChatResponse(new ChatMessage(ChatRole.Assistant, "recovered")));
    IChatClient client = provider.AsBuilder()
      .UseRetry(maxRetryAttempts: 1, retryBaseDelay: TimeSpan.Zero, logger)
      .Build();

    await client.GetResponseAsync([new(ChatRole.User, "hello")]);

    string message = Assert.Single(logger.Messages);
    Assert.Equal(LogLevel.Warning, Assert.Single(logger.Levels));
    Assert.StartsWith("[RETRY] [500 Internal Server Error]", message);
    Assert.Contains("Scheduling retry #1 in 0 ms —", message);
    Assert.EndsWith("scenario: CYCLIC SERVER ERROR.", message);
  }

  [Fact]
  public async Task RateLimiter_RejectionDoesNotInvokeProvider()
  {
    FakeChatClient provider = new(new FakeChatClientOptions());
    IChatClient client = provider.AsBuilder()
      .UseRateLimiter(permitLimit: 1, window: TimeSpan.FromMinutes(1))
      .Build();

    await client.GetResponseAsync([new(ChatRole.User, "first")]);
    RateLimitRejectedException exception = await Assert.ThrowsAsync<RateLimitRejectedException>(
      () => client.GetResponseAsync([new(ChatRole.User, "second")]));

    Assert.Equal(TimeSpan.FromMinutes(1), exception.RetryAfter);
    FakeChatClientStats stats = provider.GetStats();
    Assert.Equal(1, stats.TotalCalls);
    Assert.Equal(1, stats.SuccessfulCalls);
    Assert.Equal(0, stats.FailedCalls);
  }

  [Fact]
  public async Task OutputLimit_CapsFakeProviderResponse()
  {
    FakeChatClient provider = new(new FakeChatClientOptions());
    IChatClient client = provider.AsBuilder()
      .UseOutputLimit(maxOutputTokens: 2)
      .Build();

    ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "123456789012")]);

    Assert.Equal("12345678", response.Text);
    Assert.Equal(ChatFinishReason.Length, response.FinishReason);
  }

  [Fact]
  public async Task ExactPromptCache_RepeatedPromptInvokesProviderOnce()
  {
    DelegateChatClient provider = new(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "cached answer"))
    {
      FinishReason = ChatFinishReason.Stop
    });
    IChatClient client = provider.AsBuilder()
      .UseExactPromptCache(TimeSpan.FromMinutes(1))
      .Build();

    await client.GetResponseAsync([new(ChatRole.User, "repeat")]);
    await client.GetResponseAsync([new(ChatRole.User, "repeat")]);

    Assert.Equal(1, provider.CallCount);
  }

  [Fact]
  public async Task HybridPromptCache_ExtensionForwardsSettingsAndAvoidsRepeatedProviderCalls()
  {
    DelegateChatClient provider = new(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "provider answer"))
    {
      FinishReason = ChatFinishReason.Stop
    });
    ConstantEmbeddingGenerator embeddingGenerator = new();
    IChatClient client = provider.UseHybridPromptCache(
      embeddingGenerator,
      similarityThreshold: 1,
      cacheDuration: TimeSpan.FromMinutes(1));

    ChatResponse first = await client.GetResponseAsync([new(ChatRole.User, "first prompt")]);
    ChatResponse exact = await client.GetResponseAsync([new(ChatRole.User, "first prompt")]);
    ChatResponse semantic = await client.GetResponseAsync([new(ChatRole.User, "paraphrased prompt")]);

    Assert.Equal("miss", first.AdditionalProperties?["cacheKind"]);
    Assert.Equal("exact", exact.AdditionalProperties?["cacheKind"]);
    Assert.Equal("semantic", semantic.AdditionalProperties?["cacheKind"]);
    Assert.Equal(1, provider.CallCount);
  }

  [Fact]
  public async Task ExactPromptCache_HitBypassesTokenBudget()
  {
    DelegateChatClient provider = new(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "cached answer"))
    {
      FinishReason = ChatFinishReason.Stop
    });
    IChatClient client = provider.AsBuilder()
      .UseExactPromptCache(TimeSpan.FromMinutes(1))
      .UseTokenBudget(tokensPerWindow: 4, window: TimeSpan.FromMinutes(1), maxOutputTokens: 2)
      .Build();

    await client.GetResponseAsync([new(ChatRole.User, "12345678")]);
    await client.GetResponseAsync([new(ChatRole.User, "12345678")]);

    Assert.Equal(1, provider.CallCount);
  }

  [Fact]
  public async Task TokenBudget_OversizedRequestDoesNotInvokeProvider()
  {
    FakeChatClient provider = new(new FakeChatClientOptions());
    IChatClient client = provider.AsBuilder()
      .UseTokenBudget(tokensPerWindow: 4, window: TimeSpan.FromMinutes(1), maxOutputTokens: 2)
      .Build();

    RateLimitRejectedException exception = await Assert.ThrowsAsync<RateLimitRejectedException>(
      () => client.GetResponseAsync([new(ChatRole.User, "123456789012")]));

    Assert.Null(exception.RetryAfter);
    FakeChatClientStats stats = provider.GetStats();
    Assert.Equal(0, stats.TotalCalls);
    Assert.Equal(0, stats.SuccessfulCalls);
    Assert.Equal(0, stats.FailedCalls);
  }

  [Fact]
  public async Task TokenBudget_ExhaustedWindowIncludesRetryAfterWithoutInvokingProviderAgain()
  {
    FakeChatClient provider = new(new FakeChatClientOptions());
    IChatClient client = provider.AsBuilder()
      .UseTokenBudget(
        tokensPerWindow: 4,
        window: TimeSpan.FromMinutes(1),
        maxOutputTokens: 2)
      .Build();

    await client.GetResponseAsync([new(ChatRole.User, "12345678")]);
    RateLimitRejectedException exception = await Assert.ThrowsAsync<RateLimitRejectedException>(
      () => client.GetResponseAsync([new(ChatRole.User, "12345678")]));

    Assert.Equal(TimeSpan.FromMinutes(1), exception.RetryAfter);
    FakeChatClientStats stats = provider.GetStats();
    Assert.Equal(1, stats.TotalCalls);
    Assert.Equal(1, stats.SuccessfulCalls);
    Assert.Equal(0, stats.FailedCalls);
  }

  [Fact]
  public async Task Retry_TransientProviderFailureIsRetriedAndCanRecover()
  {
    DelegateChatClient provider = new(callCount =>
      callCount == 1
        ? throw new TestClientResultException("temporary provider failure", 500)
        : new ChatResponse(new ChatMessage(ChatRole.Assistant, "recovered")));
    IChatClient client = provider.AsBuilder()
      .UseRetry(maxRetryAttempts: 1, retryBaseDelay: TimeSpan.Zero)
      .Build();

    ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "hello")]);

    Assert.Equal("recovered", response.Text);
    Assert.Equal(2, provider.CallCount);
  }

  [Fact]
  public async Task Retry_ExhaustionLogIdentifiesPrimaryProviderFailure()
  {
    CapturingLogger logger = new();
    DelegateChatClient provider = new(_ => throw new TestClientResultException("provider unavailable", 500));
    IChatClient client = provider.AsBuilder()
      .UseRetry(maxRetryAttempts: 1, retryBaseDelay: TimeSpan.Zero, logger)
      .Build();

    await Assert.ThrowsAnyAsync<ClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")]));

    Assert.Contains(logger.Messages, message =>
      message.Contains("[PRIMARY RETRIES EXHAUSTED] [500 Internal Server Error]"));
  }

  [Theory]
  [InlineData(408)]
  [InlineData(429)]
  [InlineData(500)]
  [InlineData(502)]
  [InlineData(503)]
  [InlineData(504)]
  public async Task Retry_DocumentedTransientApiErrorIsRetried(int status)
  {
    DelegateChatClient provider = new(callCount =>
      callCount == 1
        ? throw new TestClientResultException("temporary provider failure", status)
        : new ChatResponse(new ChatMessage(ChatRole.Assistant, "recovered")));
    IChatClient client = provider.AsBuilder()
      .UseRetry(maxRetryAttempts: 1, retryBaseDelay: TimeSpan.Zero)
      .Build();

    ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "hello")]);

    Assert.Equal("recovered", response.Text);
    Assert.Equal(2, provider.CallCount);
  }

  [Fact]
  public async Task Timeout_SlowProviderThrowsTimeoutRejectedException()
  {
    CapturingLogger logger = new();
    IChatClient provider = new SlowChatClient();
    IChatClient client = provider.AsBuilder()
      .UseTimeout(TimeSpan.FromMilliseconds(25), logger)
      .Build();

    await Assert.ThrowsAsync<TimeoutRejectedException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")]));

    Assert.Equal(LogLevel.Warning, Assert.Single(logger.Levels));
  }

  [Fact]
  public async Task Retry_CallerCancellationIsNotRetried()
  {
    CancellableChatClient provider = new();
    IChatClient client = provider.AsBuilder()
      .UseRetry(maxRetryAttempts: 2, retryBaseDelay: TimeSpan.Zero)
      .Build();
    using CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromMilliseconds(25));

    await Assert.ThrowsAnyAsync<OperationCanceledException>(
      () => client.GetResponseAsync(
        [new(ChatRole.User, "hello")],
        cancellationToken: cancellationTokenSource.Token));

    Assert.Equal(1, provider.CallCount);
  }

  [Fact]
  public async Task CircuitBreaker_OpenCircuitRejectsWithoutInvokingProvider()
  {
    DelegateChatClient provider = new(_ => throw new TestClientResultException("provider unavailable", 500));
    IChatClient client = provider.AsBuilder()
      .UseCircuitBreaker(
        failureRatio: 1,
        samplingDuration: TimeSpan.FromSeconds(10),
        minimumThroughput: 2,
        breakDuration: TimeSpan.FromMinutes(1))
      .Build();

    await Assert.ThrowsAnyAsync<ClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "first")]));
    await Assert.ThrowsAnyAsync<ClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "second")]));
    await Assert.ThrowsAsync<BrokenCircuitException>(
      () => client.GetResponseAsync([new(ChatRole.User, "third")]));

    Assert.Equal(2, provider.CallCount);
  }

  [Fact]
  public async Task CircuitBreaker_HalfOpenSuccessfulProbeClosesCircuit()
  {
    DelegateChatClient provider = new(callCount =>
      callCount <= 2
        ? throw new TestClientResultException("provider unavailable", 500)
        : new ChatResponse(new ChatMessage(ChatRole.Assistant, "recovered")));
    IChatClient client = provider.AsBuilder()
      .UseCircuitBreaker(
        failureRatio: 1,
        samplingDuration: TimeSpan.FromSeconds(10),
        minimumThroughput: 2,
        breakDuration: TimeSpan.FromMilliseconds(500))
      .Build();

    await Assert.ThrowsAnyAsync<ClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "first")]));
    await Assert.ThrowsAnyAsync<ClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "second")]));
    await Assert.ThrowsAsync<BrokenCircuitException>(
      () => client.GetResponseAsync([new(ChatRole.User, "rejected")]));
    Assert.Equal(2, provider.CallCount);

    await Task.Delay(TimeSpan.FromMilliseconds(600));
    ChatResponse probeResponse = await client.GetResponseAsync([new(ChatRole.User, "probe")]);
    ChatResponse resumedResponse = await client.GetResponseAsync([new(ChatRole.User, "resumed")]);

    Assert.Equal("recovered", probeResponse.Text);
    Assert.Equal("recovered", resumedResponse.Text);
    Assert.Equal(4, provider.CallCount);
  }

  [Fact]
  public async Task Retry_NonTransientProviderFailureIsNotRetried()
  {
    DelegateChatClient provider = new(_ => throw new TestClientResultException("invalid request", 400));
    IChatClient client = provider.AsBuilder()
      .UseRetry(maxRetryAttempts: 2, retryBaseDelay: TimeSpan.Zero)
      .Build();

    ClientResultException exception = await Assert.ThrowsAnyAsync<ClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")]));

    Assert.Equal(400, exception.Status);
    Assert.Equal(1, provider.CallCount);
  }

  [Fact]
  public async Task Retry_InsufficientQuotaIsNotRetried()
  {
    DelegateChatClient provider = new(_ => throw new FakeClientResultException(
      "You exceeded your current quota.",
      429,
      "insufficient_quota"));
    IChatClient client = provider.AsBuilder()
      .UseRetry(maxRetryAttempts: 2, retryBaseDelay: TimeSpan.Zero)
      .Build();

    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")]));

    Assert.Equal("insufficient_quota", exception.ErrorCode);
    Assert.Equal(1, provider.CallCount);
  }

  [Fact]
  public async Task Fallback_NonTransientProviderFailureDoesNotUseSecondary()
  {
    DelegateChatClient primary = new(_ => throw new TestClientResultException("invalid request", 400));
    DelegateChatClient secondary = new(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "secondary answer")));
    IChatClient client = primary.AsBuilder()
      .UseFallback(secondary, "static degraded message")
      .Build();

    ClientResultException exception = await Assert.ThrowsAnyAsync<ClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")]));

    Assert.Equal(400, exception.Status);
    Assert.Equal(1, primary.CallCount);
    Assert.Equal(0, secondary.CallCount);
  }

  [Fact]
  public async Task Fallback_TransientPrimaryFailureUsesSecondaryResponse()
  {
    DelegateChatClient primary = new(_ => throw new TestClientResultException("primary unavailable", 500));
    DelegateChatClient secondary = new(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "secondary answer"))
    {
      FinishReason = ChatFinishReason.Stop,
    });
    IChatClient client = primary.AsBuilder()
      .UseFallback(secondary, "static degraded message")
      .Build();

    ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "hello")]);

    Assert.Equal("[FALLBACK: TIER 2] Secondary provider response. [DOWNGRADED MODEL] 'secondary answer'", response.Text);
    Assert.Equal(ChatFinishReason.Stop, response.FinishReason);
    Assert.Equal(1, primary.CallCount);
    Assert.Equal(1, secondary.CallCount);
  }

  [Fact]
  public async Task Fallback_CachedResponseIsExplicitlyMarked()
  {
    DelegateChatClient primary = new(callCount => callCount == 1
      ? new ChatResponse(new ChatMessage(ChatRole.Assistant, "primary answer"))
      {
        FinishReason = ChatFinishReason.Stop,
      }
      : throw new TestClientResultException("primary unavailable", 500));
    DelegateChatClient secondary = new(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "secondary answer"))
    {
      FinishReason = ChatFinishReason.Stop,
    });
    IChatClient client = primary.AsBuilder()
      .UseFallback(secondary, "static degraded message")
      .Build();

    ChatResponse primaryResponse = await client.GetResponseAsync([new(ChatRole.User, "hello")]);
    ChatResponse cachedResponse = await client.GetResponseAsync([new(ChatRole.User, "hello")]);

    Assert.Equal("primary answer", primaryResponse.Text);
    Assert.StartsWith("[FALLBACK: TIER 1] Cached response (", cachedResponse.Text);
    Assert.EndsWith(" s old). primary answer", cachedResponse.Text);
    Assert.Equal(ChatFinishReason.Stop, cachedResponse.FinishReason);
    Assert.Equal(0, secondary.CallCount);
  }

  [Fact]
  public async Task Fallback_LengthResponseDoesNotWarmCache()
  {
    DelegateChatClient primary = new(callCount => callCount == 1
      ? new ChatResponse(new ChatMessage(ChatRole.Assistant, "truncated primary answer"))
      {
        FinishReason = ChatFinishReason.Length,
      }
      : throw new TestClientResultException("primary unavailable", 500));
    DelegateChatClient secondary = new(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "secondary answer"))
    {
      FinishReason = ChatFinishReason.Stop,
    });
    IChatClient client = primary.AsBuilder()
      .UseFallback(secondary, "static degraded message")
      .Build();

    ChatResponse truncatedResponse = await client.GetResponseAsync([new(ChatRole.User, "hello")]);
    ChatResponse fallbackResponse = await client.GetResponseAsync([new(ChatRole.User, "hello")]);

    Assert.Equal(ChatFinishReason.Length, truncatedResponse.FinishReason);
    Assert.Equal("[FALLBACK: TIER 2] Secondary provider response. [DOWNGRADED MODEL] 'secondary answer'", fallbackResponse.Text);
    Assert.Equal(1, secondary.CallCount);
  }

  [Theory]
  [InlineData("Length")]
  [InlineData("ContentFilter")]
  public async Task Fallback_IncompleteSecondaryResponseUsesStaticDegradedMessage(
    string finishReasonName)
  {
    ChatFinishReason finishReason = finishReasonName == "Length"
      ? ChatFinishReason.Length
      : ChatFinishReason.ContentFilter;
    CapturingLogger logger = new();
    DelegateChatClient primary = new(_ => throw new TestClientResultException("primary unavailable", 500));
    DelegateChatClient secondary = new(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "incomplete answer"))
    {
      FinishReason = finishReason,
    });
    IChatClient client = primary.AsBuilder()
      .UseFallback(secondary, "static degraded message", logger)
      .Build();

    ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "hello")]);

    Assert.Equal("[FALLBACK: TIER 3] Static degraded response. static degraded message", response.Text);
    Assert.Equal(ChatFinishReason.Stop, response.FinishReason);
    Assert.Equal(1, primary.CallCount);
    Assert.Equal(1, secondary.CallCount);
    Assert.Contains(logger.Messages, message =>
      message.Contains($"Secondary response was incomplete (finish reason: {finishReason})"));
  }

  [Fact]
  public async Task Fallback_WhenSecondaryFailsUsesStaticDegradedMessage()
  {
    CapturingLogger logger = new();
    DelegateChatClient primary = new(_ => throw new TestClientResultException("primary unavailable", 500));
    DelegateChatClient secondary = new(_ => throw new TestClientResultException("secondary unavailable", 500));
    IChatClient client = primary.AsBuilder()
      .UseFallback(secondary, "static degraded message", logger)
      .Build();

    ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "hello")]);

    Assert.Equal("[FALLBACK: TIER 3] Static degraded response. static degraded message", response.Text);
    Assert.Equal(ChatFinishReason.Stop, response.FinishReason);
    Assert.Equal(1, primary.CallCount);
    Assert.Equal(1, secondary.CallCount);
    Assert.All(logger.Levels, level => Assert.Equal(LogLevel.Warning, level));
  }

  private sealed class DelegateChatClient(Func<int, ChatResponse> getResponse) : IChatClient
  {
    public int CallCount { get; private set; }
    public Action<IEnumerable<ChatMessage>, ChatOptions?>? OnCall { get; init; }

    public Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? chatOptions = null,
      CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      OnCall?.Invoke(messages, chatOptions);
      return Task.FromResult(getResponse(++CallCount));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? chatOptions = null,
      [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
      await Task.CompletedTask;
      cancellationToken.ThrowIfCancellationRequested();
      yield break;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
  }

  private sealed class ConstantEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
  {
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
      IEnumerable<string> values,
      EmbeddingGenerationOptions? options = null,
      CancellationToken cancellationToken = default)
    {
      GeneratedEmbeddings<Embedding<float>> embeddings =
      [
        .. values.Select(_ => new Embedding<float>(new float[] { 1, 0 }))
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

  private sealed class SlowChatClient : IChatClient
  {
    public async Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? chatOptions = null,
      CancellationToken cancellationToken = default)
    {
      await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
      return new ChatResponse(new ChatMessage(ChatRole.Assistant, "unreachable"));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? chatOptions = null,
      [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
      await Task.CompletedTask;
      cancellationToken.ThrowIfCancellationRequested();
      yield break;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
  }

  private sealed class CancellableChatClient : IChatClient
  {
    public int CallCount { get; private set; }

    public async Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? chatOptions = null,
      CancellationToken cancellationToken = default)
    {
      CallCount++;
      await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
      return new ChatResponse(new ChatMessage(ChatRole.Assistant, "unreachable"));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? chatOptions = null,
      [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
      await Task.CompletedTask;
      cancellationToken.ThrowIfCancellationRequested();
      yield break;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
  }

  private sealed class TestClientResultException : ClientResultException
  {
    public TestClientResultException(string message, int status)
      : base(message)
    {
      Status = status;
    }
  }
}
