using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.Logging;
using CostControlMiddleware;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class ResponseCacheTests
{
  [Fact]
  public async Task ExactCache_RepeatedPromptSkipsProviderAndLogsMissInsertionAndHit()
  {
    using MemoryCache cache = new(new MemoryCacheOptions());
    CountingChatClient provider = new();
    CapturingLogger logger = new();
    using IChatClient client = provider.AsBuilder()
      .UseExactResponseCache(cache, TimeSpan.FromMinutes(1), logger).Build();

    ChatResponse first = await client.GetResponseAsync("repeat", cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal("answer 1", first.Text);
    first.Messages[0].Contents[0] = new TextContent("changed by the caller");
    ChatResponse second = await client.GetResponseAsync("repeat", cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal("answer 1", second.Text);
    Assert.Equal(11, first.Usage!.InputTokenCount);
    Assert.Equal(7, first.Usage.OutputTokenCount);
    Assert.Null(second.Usage);
    Assert.Equal(ChatFinishReason.Stop, second.FinishReason);
    Assert.NotSame(first, second);
    Assert.Equal(1, provider.CallCount);
    Assert.Equal(new[]
    {
      "[RESPONSE CACHE] MISS — calling chat client.",
      "[RESPONSE CACHE] ITEM CACHED — expires in 00:01:00.",
      "[RESPONSE CACHE] HIT — chat skipped."
    }, logger.Messages);
    Assert.All(logger.Levels, level => Assert.Equal(LogLevel.Information, level));
  }

  [Theory]
  [InlineData("Explain retries")]
  [InlineData("explain retries ")]
  [InlineData("describe retries")]
  public async Task ExactCache_DifferentTextUsesAnotherEntry(string changedPrompt)
  {
    using MemoryCache cache = new(new MemoryCacheOptions());
    CountingChatClient provider = new();
    using IChatClient client = provider.AsBuilder()
      .UseExactResponseCache(cache, TimeSpan.FromMinutes(1)).Build();

    await client.GetResponseAsync("explain retries", cancellationToken: TestContext.Current.CancellationToken);
    ChatResponse changed = await client.GetResponseAsync(changedPrompt, cancellationToken: TestContext.Current.CancellationToken);
    ChatResponse repeated = await client.GetResponseAsync(changedPrompt, cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal("answer 2", changed.Text);
    Assert.Equal("answer 2", repeated.Text);
    Assert.Equal(2, provider.CallCount);
  }

  [Fact]
  public async Task ExactCache_ExpiresFromInsertionEvenIfRecentlyRead()
  {
    TestClock clock = new();
    using MemoryCache cache = new(new MemoryCacheOptions { Clock = clock });
    CountingChatClient provider = new();
    using IChatClient client = provider.AsBuilder()
      .UseExactResponseCache(cache, TimeSpan.FromMinutes(1)).Build();

    await client.GetResponseAsync("repeat", cancellationToken: TestContext.Current.CancellationToken);
    clock.UtcNow += TimeSpan.FromSeconds(59);
    ChatResponse beforeExpiry = await client.GetResponseAsync("repeat", cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal("answer 1", beforeExpiry.Text);
    Assert.Equal(1, provider.CallCount);

    clock.UtcNow += TimeSpan.FromSeconds(1);
    ChatResponse expired = await client.GetResponseAsync("repeat", cancellationToken: TestContext.Current.CancellationToken);
    ChatResponse refreshed = await client.GetResponseAsync("repeat", cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal("answer 2", expired.Text);
    Assert.Equal("answer 2", refreshed.Text);
    Assert.Equal(2, provider.CallCount);
  }

  [Fact]
  public async Task ExactCache_ProviderFailureIsNotStored()
  {
    using MemoryCache cache = new(new MemoryCacheOptions());
    CountingChatClient provider = new()
    {
      CreateResponse = call => call == 1
        ? throw new InvalidOperationException("provider failed")
        : new ChatResponse(new ChatMessage(ChatRole.Assistant, "recovered")) { FinishReason = ChatFinishReason.Stop }
    };
    CapturingLogger logger = new();
    using IChatClient client = provider.AsBuilder()
      .UseExactResponseCache(cache, TimeSpan.FromMinutes(1), logger).Build();

    await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetResponseAsync("repeat", cancellationToken: TestContext.Current.CancellationToken));
    Assert.Equal("[RESPONSE CACHE] MISS — calling chat client.", Assert.Single(logger.Messages));
    ChatResponse recovered = await client.GetResponseAsync("repeat", cancellationToken: TestContext.Current.CancellationToken);
    ChatResponse cached = await client.GetResponseAsync("repeat", cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal("recovered", recovered.Text);
    Assert.Equal("recovered", cached.Text);
    Assert.Equal(2, provider.CallCount);
  }

  private sealed class CountingChatClient : IChatClient
  {
    public int CallCount { get; private set; }
    public CancellationToken LastCancellationToken { get; private set; }
    public Func<int, ChatResponse> CreateResponse { get; init; } = call =>
      new ChatResponse(new ChatMessage(ChatRole.Assistant, $"answer {call}"))
      {
        FinishReason = ChatFinishReason.Stop,
        Usage = new() { InputTokenCount = 11, OutputTokenCount = 7 }
      };

    public Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
      LastCancellationToken = cancellationToken;
      return Task.FromResult(CreateResponse(++CallCount));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
      throw new NotSupportedException("Streaming was forwarded to the provider.");

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
  }

  private sealed class TestClock : ISystemClock
  {
    public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
  }

  private sealed class CapturingLogger : ILogger
  {
    public List<string> Messages { get; } = [];
    public List<LogLevel> Levels { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
      Func<TState, Exception?, string> formatter)
    {
      Messages.Add(formatter(state, exception));
      Levels.Add(logLevel);
    }
  }
}
