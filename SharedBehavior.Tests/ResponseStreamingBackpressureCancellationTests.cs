using System.Collections.Concurrent;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using ResponseStreamingBackpressureCancellation;
using Microsoft.Extensions.AI;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace SharedBehavior.Tests;

[Collection("Static Serilog")]
public sealed class ResponseStreamingBackpressureCancellationTests
{
  private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
  private static readonly StreamingOptions StreamOptions = new(
    ChannelCapacity: 5,
    SlowConsumerDelayMs: 250);

  [Fact]
  public async Task StreamAsync_PreservesTextOrderAndWhitespaceButFiltersEmptyUpdatesBeforeCompletion()
  {
    TaskCompletionSource finish = NewSignal();
    using ControlledChatClient provider = new(
      [new(ChatRole.Assistant, "first"), new(), new(ChatRole.Assistant, string.Empty),
        new(ChatRole.Assistant, " "), new(ChatRole.Assistant, "second")],
      finishGate: finish.Task);
    await using IAsyncEnumerator<SseItem<string>> stream = BoundedChatStream.StreamAsync(
      provider, "requested message", false, StreamOptions,
      TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
    Task<bool>? completion = null;

    try
    {
      foreach (string expected in new[] { "first", " ", "second" })
      {
        Assert.True(await AwaitAsync(stream.MoveNextAsync().AsTask()));
        AssertMessage(stream.Current, expected);
      }

      completion = stream.MoveNextAsync().AsTask();
      Assert.False(completion.IsCompleted);
      Assert.False(provider.Exited.Task.IsCompleted);
      ChatMessage message = Assert.Single(provider.Messages);
      Assert.Equal(ChatRole.User, message.Role);
      Assert.Equal("requested message", message.Text);

      finish.SetResult();
      Assert.True(await AwaitAsync(completion));
      AssertCompleted(stream.Current);
      Assert.True(provider.Exited.Task.IsCompletedSuccessfully);
      Assert.False(await AwaitAsync(stream.MoveNextAsync().AsTask()));
    }
    finally
    {
      finish.TrySetResult();
      if (completion is not null)
      {
        await AwaitAsync(completion);
      }
    }
  }

  [Fact]
  public async Task StreamAsync_EmptyProviderProducesOnlyTheCompletionEvent()
  {
    using ControlledChatClient provider = new([new(), new(ChatRole.Assistant, string.Empty)]);
    List<SseItem<string>> events = [];

    await foreach (SseItem<string> item in BoundedChatStream.StreamAsync(
      provider, "empty response", false, StreamOptions,
      TestContext.Current.CancellationToken))
    {
      events.Add(item);
    }

    AssertCompleted(Assert.Single(events));
    Assert.True(provider.Exited.Task.IsCompletedSuccessfully);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(3)]
  public async Task StreamAsync_ProviderFailureDrainsQueuedTextAndPropagatesWithoutCompletion(int chunkCount)
  {
    InvalidOperationException failure = new("Configured streaming failure.");
    ChatResponseUpdate[] updates = CreateUpdates(chunkCount);
    using ControlledChatClient provider = new(updates, failure: failure);
    List<SseItem<string>> events = [];

    InvalidOperationException actual = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
    {
      await foreach (SseItem<string> item in BoundedChatStream.StreamAsync(
        provider, "fail after queued text", false, StreamOptions,
        TestContext.Current.CancellationToken))
      {
        Assert.True(provider.Exited.Task.IsCompletedSuccessfully);
        events.Add(item);
      }
    });

    Assert.Same(failure, actual);
    Assert.Equal(Enumerable.Range(0, chunkCount).Select(index => $"chunk-{index}"), events.Select(item => item.Data));
    Assert.All(events, item => Assert.Equal("message", item.EventType));
    Assert.DoesNotContain(events, item => item.EventType == "completed");
    Assert.True(provider.Exited.Task.IsCompletedSuccessfully);
  }

  [Fact]
  public async Task StreamAsync_FullChannelBoundsProviderAdvancementUntilConsumerReadsAgain()
  {
    const int ChunkCount = 128;
    using ControlledChatClient provider = new(CreateUpdates(ChunkCount));
    using RecordingLogger logger = new();
    await using IAsyncEnumerator<SseItem<string>> stream = BoundedChatStream.StreamAsync(
      provider, "large response", false, StreamOptions,
      TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
    List<SseItem<string>> events = [];

    Assert.True(await AwaitAsync(stream.MoveNextAsync().AsTask()));
    events.Add(stream.Current);
    Assert.Equal(1, await logger.NextWaitAsync());
    Assert.Equal(2, await logger.NextWaitAsync());
    Assert.Contains(logger.Messages, message =>
      message.StartsWith("[CHANNEL WRITE] [", StringComparison.Ordinal)
        && message.EndsWith($"/{StreamOptions.ChannelCapacity}", StringComparison.Ordinal));
    Assert.Contains(logger.Messages, message =>
      message.StartsWith("[CHANNEL READ]  [", StringComparison.Ordinal)
        && message.EndsWith($"/{StreamOptions.ChannelCapacity}", StringComparison.Ordinal));

    // One delivered chunk, the configured number queued, and one pending write: no further provider reads.
    Assert.Equal(StreamOptions.ChannelCapacity + 2, provider.YieldedCount);
    Assert.False(provider.Exited.Task.IsCompleted);
    for (int consumed = 2; consumed <= StreamOptions.ChannelCapacity; consumed++)
    {
      Assert.True(await AwaitAsync(stream.MoveNextAsync().AsTask()));
      events.Add(stream.Current);
      Assert.Equal(consumed + 1, await logger.NextWaitAsync());
      Assert.Equal(StreamOptions.ChannelCapacity + consumed + 1, provider.YieldedCount);
    }

    while (await AwaitAsync(stream.MoveNextAsync().AsTask()))
    {
      events.Add(stream.Current);
    }

    Assert.Equal(ChunkCount + 1, events.Count);
    Assert.Equal(Enumerable.Range(0, ChunkCount).Select(index => $"chunk-{index}"), events.Take(ChunkCount).Select(item => item.Data));
    Assert.All(events.Take(ChunkCount), item => Assert.Equal("message", item.EventType));
    AssertCompleted(events[^1]);
    Assert.Single(events, item => item.EventType == "completed");
    Assert.Equal(ChunkCount, provider.YieldedCount);
    Assert.True(provider.Exited.Task.IsCompletedSuccessfully);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task StreamAsync_EarlyDisposalCancelsAndAwaitsBlockedProducer(bool waitingInProvider)
  {
    using ControlledChatClient provider = new(
      CreateUpdates(waitingInProvider ? 1 : 128),
      waitForCancellation: waitingInProvider,
      holdCleanup: true);
    using RecordingLogger logger = new();
    await using IAsyncEnumerator<SseItem<string>> stream = BoundedChatStream.StreamAsync(
      provider, "dispose early", false, StreamOptions,
      TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
    Task? disposal = null;

    try
    {
      Assert.True(await AwaitAsync(stream.MoveNextAsync().AsTask()));
      AssertMessage(stream.Current, "chunk-0");
      if (waitingInProvider)
      {
        await AwaitAsync(provider.WaitingForCancellation.Task);
        Assert.Equal(1, provider.YieldedCount);
      }
      else
      {
        Assert.Equal(1, await logger.NextWaitAsync());
        Assert.Equal(2, await logger.NextWaitAsync());
        Assert.Equal(StreamOptions.ChannelCapacity + 2, provider.YieldedCount);
      }

      Assert.False(provider.ProviderToken.IsCancellationRequested);
      disposal = stream.DisposeAsync().AsTask();
      await AwaitAsync(provider.CleanupStarted.Task);

      Assert.True(provider.ProviderToken.IsCancellationRequested);
      Assert.True(provider.CancellationObserved.Task.IsCompletedSuccessfully);
      Assert.False(provider.Exited.Task.IsCompleted);
      Assert.False(disposal.IsCompleted);

      provider.AllowCleanup.SetResult();
      await AwaitAsync(disposal);
      Assert.True(provider.Exited.Task.IsCompletedSuccessfully);
      Assert.DoesNotContain(logger.Messages, message => message.Contains("] COMPLETED", StringComparison.Ordinal));
    }
    finally
    {
      provider.AllowCleanup.TrySetResult();
      if (disposal is not null)
      {
        await AwaitAsync(disposal);
      }
    }
  }

  [Fact]
  public async Task StreamAsync_CallerCancellationDuringSlowConsumerDelayAwaitsProducerCleanup()
  {
    using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(
      TestContext.Current.CancellationToken);
    using ControlledChatClient provider = new(CreateUpdates(1), waitForCancellation: true, holdCleanup: true);
    using RecordingLogger logger = new();
    await using IAsyncEnumerator<SseItem<string>> stream = BoundedChatStream.StreamAsync(
      provider, "cancel delayed consumer", true, StreamOptions,
      cancellation.Token).GetAsyncEnumerator(cancellation.Token);
    Task<bool>? pendingRead = null;

    try
    {
      // The provider yields synchronously, so MoveNext reaches the consumer delay before returning.
      pendingRead = stream.MoveNextAsync().AsTask();
      await AwaitAsync(provider.WaitingForCancellation.Task);
      Assert.False(pendingRead.IsCompleted);
      cancellation.Cancel();
      await AwaitAsync(provider.CleanupStarted.Task);

      Assert.True(provider.CancellationObserved.Task.IsCompletedSuccessfully);
      Assert.True(provider.ProviderToken.IsCancellationRequested);
      Assert.False(provider.Exited.Task.IsCompleted);
      Assert.False(pendingRead.IsCompleted);

      provider.AllowCleanup.SetResult();
      Assert.False(await AwaitAsync(pendingRead));
      Assert.True(provider.Exited.Task.IsCompletedSuccessfully);
      Assert.Contains(logger.Messages, message => message.StartsWith("[STREAM] CANCELLED", StringComparison.Ordinal));
      Assert.DoesNotContain(logger.Messages, message => message.Contains("] COMPLETED", StringComparison.Ordinal));
    }
    finally
    {
      cancellation.Cancel();
      provider.AllowCleanup.TrySetResult();
      if (pendingRead is not null)
      {
        await Record.ExceptionAsync(async () => await AwaitAsync(pendingRead));
      }
    }
  }

  [Theory]
  [InlineData(0)]
  [InlineData(3)]
  public async Task StreamAsync_UnrelatedProviderCancellationFailsWithoutCompletion(int chunkCount)
  {
    OperationCanceledException failure = new("Provider cancelled without a request abort.");
    using ControlledChatClient provider = new(CreateUpdates(chunkCount), failure: failure);
    using RecordingLogger logger = new();
    List<SseItem<string>> events = [];

    await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
    {
      await foreach (SseItem<string> item in BoundedChatStream.StreamAsync(
        provider, "unrelated cancellation", false, StreamOptions,
        TestContext.Current.CancellationToken))
      {
        events.Add(item);
      }
    });

    Assert.Equal(Enumerable.Range(0, chunkCount).Select(index => $"chunk-{index}"), events.Select(item => item.Data));
    Assert.All(events, item => Assert.Equal("message", item.EventType));
    Assert.DoesNotContain(events, item => item.EventType == "completed");
    Assert.True(provider.Exited.Task.IsCompletedSuccessfully);
    Assert.False(provider.CancellationObserved.Task.IsCompleted);
    Assert.False(TestContext.Current.CancellationToken.IsCancellationRequested);
    Assert.DoesNotContain(logger.Messages, message => message.StartsWith("[STREAM]", StringComparison.Ordinal));
  }

  private static void AssertMessage(SseItem<string> item, string expected)
  {
    Assert.Equal("message", item.EventType);
    Assert.Equal(expected, item.Data);
  }

  private static void AssertCompleted(SseItem<string> item)
  {
    Assert.Equal("completed", item.EventType);
    Assert.Empty(item.Data);
  }

  private static ChatResponseUpdate[] CreateUpdates(int count) =>
    [.. Enumerable.Range(0, count).Select(index => new ChatResponseUpdate(ChatRole.Assistant, $"chunk-{index}"))];

  private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

  private static Task AwaitAsync(Task task) => task.WaitAsync(TestTimeout, TestContext.Current.CancellationToken);

  private static Task<T> AwaitAsync<T>(Task<T> task) => task.WaitAsync(TestTimeout, TestContext.Current.CancellationToken);

  private sealed class ControlledChatClient(
    ChatResponseUpdate[] updates,
    Task? finishGate = null,
    Exception? failure = null,
    bool waitForCancellation = false,
    bool holdCleanup = false) : IChatClient
  {
    private int _yieldedCount;

    public ChatMessage[] Messages { get; private set; } = [];
    public CancellationToken ProviderToken { get; private set; }
    public int YieldedCount => Volatile.Read(ref _yieldedCount);
    public TaskCompletionSource WaitingForCancellation { get; } = NewSignal();
    public TaskCompletionSource CancellationObserved { get; } = NewSignal();
    public TaskCompletionSource CleanupStarted { get; } = NewSignal();
    public TaskCompletionSource AllowCleanup { get; } = NewSignal();
    public TaskCompletionSource Exited { get; } = NewSignal();

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
      Messages = [.. messages];
      ProviderToken = cancellationToken;
      try
      {
        foreach (ChatResponseUpdate update in updates)
        {
          cancellationToken.ThrowIfCancellationRequested();
          Interlocked.Increment(ref _yieldedCount);
          yield return update;
        }

        if (finishGate is not null)
        {
          await finishGate.WaitAsync(cancellationToken);
        }

        if (waitForCancellation)
        {
          WaitingForCancellation.SetResult();
          await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        if (failure is not null)
        {
          throw failure;
        }
      }
      finally
      {
        if (cancellationToken.IsCancellationRequested)
        {
          CancellationObserved.TrySetResult();
        }

        CleanupStarted.TrySetResult();
        if (holdCleanup)
        {
          await AllowCleanup.Task;
        }

        Exited.TrySetResult();
      }
    }

    public Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
  }

  private sealed class RecordingLogger : IDisposable
  {
    private readonly Channel<int> _waits = Channel.CreateUnbounded<int>();
    private readonly Serilog.ILogger previousLogger = Log.Logger;
    private readonly Serilog.ILogger testLogger;
    private int _waitCount;

    public RecordingLogger()
    {
      testLogger = new LoggerConfiguration().WriteTo.Sink(new RecordingSink(this)).CreateLogger();
      Log.Logger = testLogger;
    }

    public ConcurrentQueue<string> Messages { get; } = new();

    public Task<int> NextWaitAsync() => AwaitAsync(_waits.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask());

    private void Emit(LogEvent logEvent)
    {
      string message = logEvent.RenderMessage();
      Messages.Enqueue(message);
      if (message.StartsWith("[BACKPRESSURE wait #", StringComparison.Ordinal)
        && message.Contains("] PAUSED", StringComparison.Ordinal))
      {
        _waits.Writer.TryWrite(Interlocked.Increment(ref _waitCount));
      }
    }

    public void Dispose()
    {
      Log.Logger = previousLogger;
      (testLogger as IDisposable)?.Dispose();
    }

    private sealed class RecordingSink(RecordingLogger owner) : ILogEventSink
    {
      public void Emit(LogEvent logEvent) => owner.Emit(logEvent);
    }
  }
}
