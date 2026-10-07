using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FakeChatClientTool;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class ResponseStreamingTests
{
  private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

  [Fact]
  public async Task Stream_DeliversFirstChunkBeforeProviderFinishesAndCompletesOnlyAfterSuccess()
  {
    using GatedChatClient provider = new();
    await using StreamingFactory factory = new(chatClient: provider);
    using HttpClient client = factory.CreateClient();
    using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    cancellation.CancelAfter(TestTimeout);
    using HttpResponseMessage response = await client.GetAsync(
      "/stream?message=incremental&provider=Fake", HttpCompletionOption.ResponseHeadersRead, cancellation.Token);
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
    await using Stream body = await response.Content.ReadAsStreamAsync(cancellation.Token);
    await using IAsyncEnumerator<SseItem<string>> stream = SseParser.Create(body)
      .EnumerateAsync(cancellation.Token).GetAsyncEnumerator(cancellation.Token);
    Task<bool>? pendingRead = null;

    try
    {
      Assert.True(await AwaitAsync(stream.MoveNextAsync().AsTask()));
      AssertMessage(stream.Current, "first");
      await AwaitAsync(provider.Waiting.Task);
      Assert.False(provider.Exited.Task.IsCompleted);
      ChatMessage message = Assert.Single(provider.Messages);
      Assert.Equal(ChatRole.User, message.Role);
      Assert.Equal("incremental", message.Text);

      pendingRead = stream.MoveNextAsync().AsTask();
      Assert.False(pendingRead.IsCompleted);
      provider.Continue.SetResult();

      List<SseItem<string>> events = [];
      Assert.True(await AwaitAsync(pendingRead));
      events.Add(stream.Current);
      while (await AwaitAsync(stream.MoveNextAsync().AsTask()))
      {
        events.Add(stream.Current);
      }

      Assert.Collection(events,
        item => AssertMessage(item, " "),
        item => AssertMessage(item, "second"),
        AssertCompleted);
      Assert.True(provider.Exited.Task.IsCompletedSuccessfully);
      Assert.False(provider.CancellationObserved);
    }
    finally
    {
      provider.Continue.TrySetResult();
      if (pendingRead is not null)
      {
        await Record.ExceptionAsync(async () => await AwaitAsync(pendingRead));
      }
    }
  }

  [Theory]
  [InlineData(false, false, false)]
  [InlineData(false, true, false)]
  [InlineData(false, false, true)]
  [InlineData(false, true, true)]
  [InlineData(true, false, false)]
  [InlineData(true, true, false)]
  public async Task StreamEndpoint_FailureOrCancellationAwaitsProviderCleanupWithoutCompletion(
    bool cancel, bool afterFirstText, bool providerCancelled)
  {
    Exception failure = providerCancelled
      ? new OperationCanceledException("Provider cancelled without a request abort.")
      : new InvalidOperationException("Configured baseline streaming failure.");
    using GatedChatClient provider = new(cancel ? null : failure, emitFirstText: afterFirstText, holdCleanup: true);
    await using StreamingFactory factory = new(chatClient: provider);
    await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
    using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    using MemoryStream body = new();
    DefaultHttpContext context = new()
    {
      RequestServices = scope.ServiceProvider,
      RequestAborted = cancellation.Token
    };
    context.Request.Method = HttpMethods.Get;
    context.Request.Path = "/stream";
    context.Request.QueryString = new QueryString("?message=interrupt&provider=Fake");
    context.Response.Body = body;
    RouteEndpoint endpoint = Assert.Single(factory.Services.GetRequiredService<EndpointDataSource>()
      .Endpoints.OfType<RouteEndpoint>(), candidate => candidate.RoutePattern.RawText == "/stream");
    context.SetEndpoint(endpoint);

    // Invoke the real mapped endpoint with a readable output stream, even after the request is cancelled.
    Task execution = endpoint.RequestDelegate!(context);
    try
    {
      await AwaitAsync(provider.Waiting.Task);
      Assert.False(execution.IsCompleted);
      if (cancel) cancellation.Cancel(); else provider.Continue.SetResult();
      await AwaitAsync(provider.CleanupStarted.Task);
      Assert.False(provider.Exited.Task.IsCompleted);
      Assert.False(execution.IsCompleted);
      provider.AllowCleanup.SetResult();
      if (cancel)
      {
        await AwaitAsync(execution);
      }
      else if (providerCancelled)
      {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AwaitAsync(execution));
        Assert.False(cancellation.IsCancellationRequested);
      }
      else
      {
        InvalidOperationException actual = await Assert.ThrowsAsync<InvalidOperationException>(() => AwaitAsync(execution));
        Assert.Same(failure, actual);
      }

      Assert.True(provider.Exited.Task.IsCompletedSuccessfully);
      Assert.Equal(cancel, provider.CancellationObserved);
      Assert.Equal("interrupt", Assert.Single(provider.Messages).Text);
      body.Position = 0;
      List<SseItem<string>> events = await ReadEventsAsync(body);
      if (afterFirstText) AssertMessage(Assert.Single(events), "first"); else Assert.Empty(events);
      Assert.DoesNotContain(events, item => item.EventType == "completed");
    }
    finally
    {
      cancellation.Cancel();
      provider.Continue.TrySetResult();
      provider.AllowCleanup.TrySetResult();
      await Record.ExceptionAsync(() => AwaitAsync(execution));
    }
  }

  [Fact]
  public async Task Stream_ExplicitFakeProviderWorksWithoutOpenAiConfigurationAndCompletesInOrder()
  {
    await using StreamingFactory factory = new(apiKey: null, modelId: null);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.GetAsync(
      "/stream?message=offline%20chunks&provider=Fake", HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
    await using Stream body = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
    List<SseItem<string>> events = await ReadEventsAsync(body);
    Assert.Collection(events,
      item => AssertMessage(item, "offline "),
      item => AssertMessage(item, "chunks"),
      AssertCompleted);
    FakeChatClient provider = Assert.IsType<FakeChatClient>(factory.Services.GetRequiredKeyedService<IChatClient>("FAKE"));
    Assert.Equal(1, provider.GetStats().TotalCalls);
    Assert.Equal(1, provider.GetStats().SuccessfulCalls);
    Assert.Equal(0, provider.GetStats().FailedCalls);
  }

  [Fact]
  public async Task OpenApi_StreamRequiresMessageAndProviderButNoSlowConsumerParameter()
  {
    await using StreamingFactory factory = new();
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    JsonElement document = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);
    JsonElement operation = document.GetProperty("paths").GetProperty("/stream").GetProperty("get");
    JsonElement[] parameters = [.. operation.GetProperty("parameters").EnumerateArray()];
    Assert.Equal(new[] { "message", "provider" }, parameters.Select(parameter => parameter.GetProperty("name").GetString())
      .OrderBy(name => name, StringComparer.Ordinal));
    JsonElement message = Assert.Single(parameters, parameter => parameter.GetProperty("name").GetString() == "message");
    Assert.Equal("query", message.GetProperty("in").GetString());
    Assert.True(message.GetProperty("required").GetBoolean());
    JsonElement provider = Assert.Single(parameters, parameter => parameter.GetProperty("name").GetString() == "provider");
    Assert.Equal("query", provider.GetProperty("in").GetString());
    Assert.True(provider.GetProperty("required").GetBoolean());
    Assert.Equal("string", provider.GetProperty("schema").GetProperty("type").GetString());
    Assert.False(provider.GetProperty("schema").TryGetProperty("default", out _));
    Assert.True(operation.GetProperty("responses").GetProperty("200").GetProperty("content")
      .TryGetProperty("text/event-stream", out _));
    Assert.True(operation.GetProperty("responses").GetProperty("400").GetProperty("content")
      .TryGetProperty("application/problem+json", out _));
    Assert.True(operation.GetProperty("responses").GetProperty("503").GetProperty("content")
      .TryGetProperty("application/problem+json", out _));
    Assert.DoesNotContain("slowConsumer", operation.GetRawText());
  }

  [Fact]
  public async Task OpenAiSelection_RegistersBothKeyedClientsWithoutProviderCalls()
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
    List<SseItem<string>> events = await ReadEventsAsync(body);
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

  private static async Task<List<SseItem<string>>> ReadEventsAsync(Stream body)
  {
    List<SseItem<string>> events = [];
    await foreach (SseItem<string> item in SseParser.Create(body).EnumerateAsync(TestContext.Current.CancellationToken))
    {
      events.Add(item);
    }

    return events;
  }

  private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
  private static Task AwaitAsync(Task task) => task.WaitAsync(TestTimeout, TestContext.Current.CancellationToken);
  private static Task<T> AwaitAsync<T>(Task<T> task) => task.WaitAsync(TestTimeout, TestContext.Current.CancellationToken);

  private sealed class StreamingFactory(
    IChatClient? chatClient = null,
    IChatClient? openAiClient = null,
    string? apiKey = StreamingFactory.DummyApiKey,
    string? modelId = StreamingFactory.ModelId) : WebApplicationFactory<ResponseStreaming.Program>
  {
    public const string DummyApiKey = "offline-dummy-key-not-a-real-credential";
    public const string ModelId = "offline-baseline-model";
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

  private sealed class GatedChatClient(
    Exception? failure = null,
    bool emitFirstText = true,
    bool holdCleanup = false) : IChatClient
  {
    public ChatMessage[] Messages { get; private set; } = [];
    public bool CancellationObserved { get; private set; }
    public TaskCompletionSource Waiting { get; } = NewSignal();
    public TaskCompletionSource Continue { get; } = NewSignal();
    public TaskCompletionSource CleanupStarted { get; } = NewSignal();
    public TaskCompletionSource AllowCleanup { get; } = NewSignal();
    public TaskCompletionSource Exited { get; } = NewSignal();

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
      Messages = [.. messages];
      try
      {
        if (emitFirstText) yield return new ChatResponseUpdate(ChatRole.Assistant, "first");
        Waiting.SetResult();
        await Continue.Task.WaitAsync(cancellationToken);
        if (failure is not null)
        {
          throw failure;
        }

        yield return new ChatResponseUpdate();
        yield return new ChatResponseUpdate(ChatRole.Assistant, string.Empty);
        yield return new ChatResponseUpdate(ChatRole.Assistant, " ");
        yield return new ChatResponseUpdate(ChatRole.Assistant, "second");
        yield return new ChatResponseUpdate(ChatRole.Assistant, string.Empty) { FinishReason = ChatFinishReason.Stop };
      }
      finally
      {
        CancellationObserved = cancellationToken.IsCancellationRequested;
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
}
