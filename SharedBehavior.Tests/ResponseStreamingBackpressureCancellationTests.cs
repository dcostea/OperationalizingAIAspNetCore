using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using FakeChatClientTool;
using ResponseStreamingBackpressureCancellation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class ResponseStreamingBackpressureCancellationTests
{
  private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
  private static readonly StreamingOptions StreamOptions = new();

  [Fact]
  public async Task StreamAsync_PreservesTextOrderAndWhitespaceButFiltersEmptyUpdatesBeforeCompletion()
  {
    TaskCompletionSource finish = NewSignal();
    using ControlledChatClient provider = new(
      [new(ChatRole.Assistant, "first"), new(), new(ChatRole.Assistant, string.Empty),
        new(ChatRole.Assistant, " "), new(ChatRole.Assistant, "second")],
      finishGate: finish.Task);
    await using IAsyncEnumerator<SseItem<string>> stream = BoundedChatStream.StreamAsync(
      provider, "requested message", false, StreamOptions, NullLogger.Instance, 1,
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
      provider, "empty response", false, StreamOptions, NullLogger.Instance, 2,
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
        provider, "fail after queued text", false, StreamOptions, NullLogger.Instance, 3,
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
    RecordingLogger logger = new();
    await using IAsyncEnumerator<SseItem<string>> stream = BoundedChatStream.StreamAsync(
      provider, "large response", false, StreamOptions, logger, 4,
      TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
    List<SseItem<string>> events = [];

    Assert.True(await AwaitAsync(stream.MoveNextAsync().AsTask()));
    events.Add(stream.Current);
    Assert.Equal(1, await logger.NextWaitAsync());
    Assert.Equal(2, await logger.NextWaitAsync());
    Assert.Contains(logger.Messages, message =>
      message.StartsWith("[CHANNEL request #4] WRITE [", StringComparison.Ordinal)
        && message.EndsWith($"/{StreamOptions.ChannelCapacity}", StringComparison.Ordinal));
    Assert.Contains(logger.Messages, message =>
      message.StartsWith("[CHANNEL request #4] READ  [", StringComparison.Ordinal)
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
    RecordingLogger logger = new();
    await using IAsyncEnumerator<SseItem<string>> stream = BoundedChatStream.StreamAsync(
      provider, "dispose early", false, StreamOptions, logger, 5,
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
    RecordingLogger logger = new();
    await using IAsyncEnumerator<SseItem<string>> stream = BoundedChatStream.StreamAsync(
      provider, "cancel delayed consumer", true, StreamOptions, logger, 6,
      cancellation.Token).GetAsyncEnumerator(cancellation.Token);
    Task<bool>? pendingRead = null;

    try
    {
      // The provider yields synchronously, so MoveNext reaches the consumer delay before returning.
      pendingRead = stream.MoveNextAsync().AsTask();
      Assert.True(provider.WaitingForCancellation.Task.IsCompletedSuccessfully);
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
      Assert.Contains(logger.Messages, message => message.StartsWith("[STREAM #6] CANCEL REQUESTED", StringComparison.Ordinal));
      Assert.Contains(logger.Messages, message => message.StartsWith("[STREAM #6] CANCELLED", StringComparison.Ordinal));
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
    RecordingLogger logger = new();
    List<SseItem<string>> events = [];

    await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
    {
      await foreach (SseItem<string> item in BoundedChatStream.StreamAsync(
        provider, "unrelated cancellation", false, StreamOptions, logger, 7,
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
    Assert.DoesNotContain(logger.Messages, message => message.StartsWith("[STREAM #7]", StringComparison.Ordinal));
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task Stream_RequestCancellationWaitsForCleanupWithoutEscapingTheEndpoint(bool afterFirstText)
  {
    using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(
      TestContext.Current.CancellationToken);
    using ControlledChatClient provider = new(CreateUpdates(afterFirstText ? 1 : 0),
      waitForCancellation: true, holdCleanup: true);
    RequestObserver observer = new(cancellation.Token);
    await using StreamingFactory factory = new(chatClient: provider, observer: observer);
    using HttpClient client = factory.CreateClient();
    Task<HttpResponseMessage> request = client.GetAsync("/stream?message=cancel&provider=Fake",
      HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);

    try
    {
      await AwaitAsync(provider.WaitingForCancellation.Task);
      if (afterFirstText)
      {
        using HttpResponseMessage response = await AwaitAsync(request);
        await using Stream body = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
        await using IAsyncEnumerator<SseItem<string>> events = SseParser.Create(body)
          .EnumerateAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        Assert.True(await AwaitAsync(events.MoveNextAsync().AsTask()));
        AssertMessage(events.Current, "chunk-0");
        await CancelAndCheckCleanupAsync();
        Assert.False(await AwaitAsync(events.MoveNextAsync().AsTask()));
      }
      else
      {
        await CancelAndCheckCleanupAsync();
        using HttpResponseMessage response = await AwaitAsync(request);
        Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
      }

      Assert.Null(observer.Failure);
      Assert.True(provider.CancellationObserved.Task.IsCompletedSuccessfully);
      Assert.True(provider.Exited.Task.IsCompletedSuccessfully);
    }
    finally
    {
      cancellation.Cancel();
      provider.AllowCleanup.TrySetResult();
      await Record.ExceptionAsync(async () =>
      {
        using HttpResponseMessage response = await AwaitAsync(request);
      });
    }

    async Task CancelAndCheckCleanupAsync()
    {
      cancellation.Cancel();
      await AwaitAsync(provider.CleanupStarted.Task);
      Assert.False(provider.Exited.Task.IsCompleted);
      Assert.False(observer.Exited.Task.IsCompleted);
      provider.AllowCleanup.SetResult();
      await AwaitAsync(observer.Exited.Task);
    }
  }

  [Theory]
  [InlineData(false, false)]
  [InlineData(false, true)]
  [InlineData(true, false)]
  [InlineData(true, true)]
  public async Task StreamEndpoint_ProviderFailureAwaitsCleanupAndEscapesWithoutCompletion(
    bool providerCancelled, bool afterFirstText)
  {
    Exception failure = providerCancelled
      ? new OperationCanceledException("Provider cancelled without a request abort.")
      : new InvalidOperationException("Provider failed.");
    TaskCompletionSource finish = NewSignal();
    using ControlledChatClient provider = new(CreateUpdates(afterFirstText ? 1 : 0),
      finishGate: finish.Task, failure: failure, holdCleanup: true);
    await using StreamingFactory factory = new(chatClient: provider);
    await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
    using MemoryStream body = new();
    DefaultHttpContext context = new()
    {
      RequestServices = scope.ServiceProvider,
      RequestAborted = TestContext.Current.CancellationToken
    };
    context.Request.Method = HttpMethods.Get;
    context.Request.Path = "/stream";
    context.Request.QueryString = new QueryString("?message=fail&provider=Fake");
    context.Response.Body = body;
    RouteEndpoint endpoint = Assert.Single(factory.Services.GetRequiredService<EndpointDataSource>()
      .Endpoints.OfType<RouteEndpoint>(), candidate => candidate.RoutePattern.RawText == "/stream");
    context.SetEndpoint(endpoint);

    // Keep SSE output readable after a failure so a false completion event cannot hide behind a disconnect.
    Task execution = endpoint.RequestDelegate!(context);
    try
    {
      finish.SetResult();
      await AwaitAsync(provider.CleanupStarted.Task);
      Assert.False(provider.Exited.Task.IsCompleted);
      Assert.False(execution.IsCompleted);
      provider.AllowCleanup.SetResult();
      if (providerCancelled)
      {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AwaitAsync(execution));
      }
      else
      {
        InvalidOperationException actual = await Assert.ThrowsAsync<InvalidOperationException>(() => AwaitAsync(execution));
        Assert.Same(failure, actual);
      }

      Assert.True(provider.Exited.Task.IsCompletedSuccessfully);
      Assert.False(provider.CancellationObserved.Task.IsCompleted);
      Assert.False(context.RequestAborted.IsCancellationRequested);
      body.Position = 0;
      List<SseItem<string>> events = [];
      await foreach (SseItem<string> item in SseParser.Create(body).EnumerateAsync(TestContext.Current.CancellationToken))
      {
        events.Add(item);
      }
      if (afterFirstText) AssertMessage(Assert.Single(events), "chunk-0"); else Assert.Empty(events);
      Assert.DoesNotContain(events, item => item.EventType == "completed");
    }
    finally
    {
      finish.TrySetResult();
      provider.AllowCleanup.TrySetResult();
      await Record.ExceptionAsync(() => AwaitAsync(execution));
    }
  }

  [Fact]
  public async Task Stream_ExplicitFakeWorksUnconfiguredWithOptionalOrExplicitSlowConsumer()
  {
    await using StreamingFactory factory = new(apiKey: null, modelId: null);
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = Assert.IsType<FakeChatClient>(factory.Services.GetRequiredKeyedService<IChatClient>("FAKE"));

    foreach (string query in new[] { string.Empty, "&slowConsumer=false", "&slowConsumer=true" })
    {
      using HttpResponseMessage response = await client.GetAsync(
        $"/stream?message=offline%20chunks&provider=Fake{query}", HttpCompletionOption.ResponseHeadersRead,
        TestContext.Current.CancellationToken);
      Assert.Equal(HttpStatusCode.OK, response.StatusCode);
      Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
      await using Stream body = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
      List<SseItem<string>> events = [];
      await foreach (SseItem<string> item in SseParser.Create(body).EnumerateAsync(TestContext.Current.CancellationToken))
      {
        events.Add(item);
      }

      Assert.Collection(events,
        item => AssertMessage(item, "offline "),
        item => AssertMessage(item, "chunks"),
        AssertCompleted);
      Assert.Equal("offline chunks", string.Concat(events.Where(item => item.EventType == "message").Select(item => item.Data)));
    }

    Assert.Equal(3, provider.GetStats().TotalCalls);
    Assert.Equal(3, provider.GetStats().SuccessfulCalls);
    Assert.Equal(0, provider.GetStats().FailedCalls);
  }

  [Fact]
  public async Task OpenApi_StreamRequiresMessageAndProviderWithOptionalSlowConsumerAndProblemResponses()
  {
    await using StreamingFactory factory = new();
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    JsonElement document = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);
    JsonElement operation = document.GetProperty("paths").GetProperty("/stream").GetProperty("get");
    JsonElement[] parameters = [.. operation.GetProperty("parameters").EnumerateArray()];
    Assert.Equal(new[] { "message", "provider", "slowConsumer" }, parameters.Select(parameter => parameter.GetProperty("name").GetString())
      .OrderBy(name => name, StringComparer.Ordinal));
    JsonElement message = Assert.Single(parameters, parameter => parameter.GetProperty("name").GetString() == "message");
    Assert.Equal("query", message.GetProperty("in").GetString());
    Assert.True(message.GetProperty("required").GetBoolean());
    JsonElement provider = Assert.Single(parameters, parameter => parameter.GetProperty("name").GetString() == "provider");
    Assert.Equal("query", provider.GetProperty("in").GetString());
    Assert.True(provider.GetProperty("required").GetBoolean());
    Assert.Equal("string", provider.GetProperty("schema").GetProperty("type").GetString());
    Assert.False(provider.GetProperty("schema").TryGetProperty("default", out _));
    JsonElement slowConsumer = Assert.Single(parameters, parameter => parameter.GetProperty("name").GetString() == "slowConsumer");
    Assert.Equal("query", slowConsumer.GetProperty("in").GetString());
    Assert.False(slowConsumer.TryGetProperty("required", out JsonElement required) && required.GetBoolean());
    Assert.Equal("boolean", slowConsumer.GetProperty("schema").GetProperty("type").GetString());
    Assert.False(slowConsumer.GetProperty("schema").GetProperty("default").GetBoolean());
    Assert.True(operation.GetProperty("responses").GetProperty("200").GetProperty("content")
      .TryGetProperty("text/event-stream", out _));
    Assert.True(operation.GetProperty("responses").GetProperty("400").GetProperty("content")
      .TryGetProperty("application/problem+json", out _));
    Assert.True(operation.GetProperty("responses").GetProperty("503").GetProperty("content")
      .TryGetProperty("application/problem+json", out _));
  }

  [Fact]
  public async Task OpenAiSelection_RegistersBothKeyedClientsWithoutCallingProvider()
  {
    await using StreamingFactory factory = new();
    Assert.Null(factory.Services.GetService<IChatClient>());
    FakeChatClient fake = Assert.IsType<FakeChatClient>(factory.Services.GetRequiredKeyedService<IChatClient>("FAKE"));
    Assert.Equal(0, fake.GetStats().TotalCalls);
    IChatClient provider = factory.Services.GetRequiredKeyedService<IChatClient>("OPENAI");

    Assert.IsType<OpenAI.Chat.ChatClient>(provider.GetService(typeof(OpenAI.Chat.ChatClient)));
    ChatClientMetadata metadata = Assert.IsType<ChatClientMetadata>(provider.GetService(typeof(ChatClientMetadata)));
    Assert.Equal("openai", metadata.ProviderName, ignoreCase: true);
    Assert.Equal(StreamingFactory.ModelId, metadata.DefaultModelId);
  }

  [Theory]
  [InlineData("Fake", "fake")]
  [InlineData("OpenAI", "openai")]
  public async Task Stream_PerRequestProviderSelectionIsCaseInsensitiveAndIndependent(string firstProvider, string firstText)
  {
    using RecordingChatClient fake = new("fake");
    using RecordingChatClient openAi = new("openai");
    await using StreamingFactory factory = new(fake, openAi);
    using HttpClient client = factory.CreateClient();
    Assert.Equal(0, factory.FakeResolutions);
    Assert.Equal(0, factory.OpenAiResolutions);
    int fakeCalls = 0;
    int openAiCalls = 0;

    foreach ((string query, string expected) in new[]
    {
      ($"&provider={firstProvider}", firstText), ("&provider=fAkE", "fake"),
      ("&provider=oPeNaI", "openai"), ("&provider=FAKE", "fake"), ("&provider=OPENAI", "openai")
    })
    {
      await AssertStreamAsync(client, query, expected);
      if (expected == "fake") fakeCalls++; else openAiCalls++;
      Assert.Equal(fakeCalls, fake.Requests.Count);
      Assert.Equal(openAiCalls, openAi.Requests.Count);
      Assert.Equal(fakeCalls == 0 ? 0 : 1, factory.FakeResolutions);
      Assert.Equal(openAiCalls == 0 ? 0 : 1, factory.OpenAiResolutions);
    }

    Assert.All(fake.Requests.Concat(openAi.Requests), messages =>
    {
      ChatMessage message = Assert.Single(messages);
      Assert.Equal(ChatRole.User, message.Role);
      Assert.Equal("selected request", message.Text);
    });
  }

  [Theory]
  [InlineData("/stream?message=missing%20provider")]
  [InlineData("/stream?provider=Fake")]
  [InlineData("/stream?provider=OpenAI")]
  [InlineData("/stream?provider=unknown")]
  [InlineData("/stream")]
  public async Task Stream_MissingRequiredQueryReturnsBadRequestBeforeResolvingEitherClient(string url)
  {
    using RecordingChatClient fake = new("fake");
    using RecordingChatClient openAi = new("openai");
    await using StreamingFactory factory = new(fake, openAi);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.GetAsync(url, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    Assert.Equal(0, factory.FakeResolutions);
    Assert.Equal(0, factory.OpenAiResolutions);
    Assert.Empty(fake.Requests);
    Assert.Empty(openAi.Requests);
  }

  [Theory]
  [InlineData("")]
  [InlineData(" \t ")]
  [InlineData("unknown")]
  [InlineData("OPENAI-v2")]
  public async Task Stream_EmptyOrUnknownProviderReturnsProblemBeforeResolvingEitherClient(string provider)
  {
    using RecordingChatClient fake = new("fake");
    using RecordingChatClient openAi = new("openai");
    await using StreamingFactory factory = new(fake, openAi, apiKey: null, modelId: null);
    using HttpClient client = factory.CreateClient();

    await AssertProblemAsync(client, $"&provider={Uri.EscapeDataString(provider)}", HttpStatusCode.BadRequest, "Unknown provider");

    Assert.Equal(0, factory.FakeResolutions);
    Assert.Equal(0, factory.OpenAiResolutions);
    Assert.Empty(fake.Requests);
    Assert.Empty(openAi.Requests);
  }

  [Theory]
  [InlineData(null, null)]
  [InlineData(null, StreamingFactory.ModelId)]
  [InlineData("", StreamingFactory.ModelId)]
  [InlineData(" \t ", StreamingFactory.ModelId)]
  [InlineData(StreamingFactory.DummyApiKey, null)]
  [InlineData(StreamingFactory.DummyApiKey, "")]
  [InlineData(StreamingFactory.DummyApiKey, " \t ")]
  public async Task Stream_UnconfiguredOpenAiReturnsProblemBeforeResolvingEitherClient(string? apiKey, string? modelId)
  {
    using RecordingChatClient fake = new("fake");
    using RecordingChatClient openAi = new("openai");
    await using StreamingFactory factory = new(fake, openAi, apiKey, modelId);
    using HttpClient client = factory.CreateClient();

    await AssertProblemAsync(client, "&provider=oPeNaI", HttpStatusCode.ServiceUnavailable,
      "OpenAI is not configured",
      "Configure OpenAI:ApiKey and OpenAI:ModelId on the server, then restart the app.");

    Assert.Equal(0, factory.FakeResolutions);
    Assert.Equal(0, factory.OpenAiResolutions);
    Assert.Empty(fake.Requests);
    Assert.Empty(openAi.Requests);
  }

  private static async Task AssertStreamAsync(HttpClient client, string query, string expected)
  {
    using HttpResponseMessage response = await client.GetAsync($"/stream?message=selected%20request{query}",
      HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
    await using Stream body = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
    List<SseItem<string>> events = [];
    await foreach (SseItem<string> item in SseParser.Create(body).EnumerateAsync(TestContext.Current.CancellationToken))
    {
      events.Add(item);
    }
    Assert.Collection(events, item => AssertMessage(item, expected), AssertCompleted);
  }

  private static async Task AssertProblemAsync(HttpClient client, string query, HttpStatusCode status, string title,
    string? detail = null)
  {
    using HttpResponseMessage response = await client.GetAsync($"/stream?message=rejected{query}", TestContext.Current.CancellationToken);
    Assert.Equal(status, response.StatusCode);
    Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
    Assert.Equal(title, problem.GetProperty("title").GetString());
    if (detail is not null) Assert.Equal(detail, problem.GetProperty("detail").GetString());
    Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("type").GetString()));
    Assert.DoesNotContain(StreamingFactory.DummyApiKey, problem.GetRawText());
    Assert.DoesNotContain(StreamingFactory.ModelId, problem.GetRawText());
    Assert.DoesNotContain("completed", problem.GetRawText());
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

  private sealed class StreamingFactory(
    IChatClient? chatClient = null,
    IChatClient? openAiClient = null,
    string? apiKey = StreamingFactory.DummyApiKey,
    string? modelId = StreamingFactory.ModelId,
    RequestObserver? observer = null) : WebApplicationFactory<ResponseStreamingBackpressureCancellation.Program>
  {
    public const string DummyApiKey = "offline-dummy-key-not-a-real-credential";
    public const string ModelId = "offline-test-model";
    public int FakeResolutions { get; private set; }
    public int OpenAiResolutions { get; private set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.Sources.Clear();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["FakeChatClientOptions:Scenario"] = "None",
          ["FakeChatClientOptions:LatencyMs"] = "0",
          ["FakeChatClientOptions:StreamingChunkDelayMs"] = "0",
          ["Streaming:ChannelCapacity"] = "5",
          ["Streaming:SlowConsumerDelayMs"] = "1",
          ["OpenAI:ApiKey"] = apiKey,
          ["OpenAI:ModelId"] = modelId
        });
      });
      builder.ConfigureTestServices(services =>
      {
        if (chatClient is not null)
        {
          services.RemoveAllKeyed<IChatClient>("FAKE");
          services.AddKeyedChatClient("FAKE", _ =>
          {
            FakeResolutions++;
            return chatClient;
          });
        }
        if (openAiClient is not null)
        {
          services.RemoveAllKeyed<IChatClient>("OPENAI");
          services.AddKeyedChatClient("OPENAI", _ =>
          {
            OpenAiResolutions++;
            return openAiClient;
          });
        }
        if (observer is not null) services.AddSingleton<IStartupFilter>(observer);
      });
    }
  }

  private sealed class RecordingChatClient(string text) : IChatClient
  {
    public List<ChatMessage[]> Requests { get; } = [];

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      Requests.Add([.. messages]);
      yield return new ChatResponseUpdate(ChatRole.Assistant, text);
      await Task.CompletedTask;
    }

    public Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
  }

  private sealed class RequestObserver(CancellationToken requestAborted) : IStartupFilter
  {
    public Exception? Failure { get; private set; }
    public TaskCompletionSource Exited { get; } = NewSignal();

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
      app.Use(async (context, nextMiddleware) =>
      {
        // Simulate request abortion without losing the test client's response body.
        context.RequestAborted = requestAborted;
        try
        {
          await nextMiddleware(context);
        }
        catch (Exception exception)
        {
          Failure = exception;
          throw;
        }
        finally
        {
          Exited.TrySetResult();
        }
      });
      next(app);
    };
  }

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

  private sealed class RecordingLogger : ILogger
  {
    private readonly Channel<int> _waits = Channel.CreateUnbounded<int>();
    private int _waitCount;

    public ConcurrentQueue<string> Messages { get; } = new();

    public Task<int> NextWaitAsync() => AwaitAsync(_waits.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask());

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
      string message = formatter(state, exception);
      Messages.Enqueue(message);
      if (message.StartsWith("[BACKPRESSURE request #", StringComparison.Ordinal)
        && message.Contains("] PAUSED", StringComparison.Ordinal))
      {
        _waits.Writer.TryWrite(Interlocked.Increment(ref _waitCount));
      }
    }
  }
}
