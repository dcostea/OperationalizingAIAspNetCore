using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BackgroundResponseStreaming;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenAI;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class BackgroundResponseStreamingTests
{
  private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
  private static CancellationToken TestToken => TestContext.Current.CancellationToken;

  [Fact]
  public async Task Streaming_AcceptsThenResumesAndRemovesTheCompletedJob()
  {
    ContinuationToken first = new();
    ContinuationToken next = new();
    using ScriptedClient provider = new([ContinuesWith(first, "initial "), ContinuesWith(new ContinuationToken(), "must not be read")],
      [ContinuesWith(next, "line one\nline two 🚀"), Done()]);
    await using StreamFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();

    Uri location = await SubmitAsync(client, "original prompt");
    StreamCall submission = Assert.Single(provider.Calls);
    Assert.Equal("original prompt", Assert.Single(submission.Messages).Text);
    Assert.True(submission.Options!.AllowBackgroundResponses);
    Assert.Null(submission.Options.ContinuationToken);
    Assert.Equal(1, provider.Disposals);

    List<SseItem<string>> events = await ReadEventsAsync(client, location);
    Assert.Collection(events,
      item => AssertEvent(item, "snapshot", "initial "),
      item => AssertEvent(item, "message", "line one\nline two 🚀"),
      item => AssertEvent(item, "completed", ""));
    Assert.Equal(2, provider.Calls.Count);
    AssertResume(provider.Calls[1], first);

    using HttpResponseMessage removed = await client.GetAsync(location, TestToken);
    Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
    Assert.Equal(2, provider.Calls.Count);
    Assert.Equal(2, provider.Disposals);
  }

  [Fact]
  public async Task Streaming_ImmediatelyCompletedSubmissionReturnsOnlyTheLocalResult()
  {
    using ScriptedClient provider = new([Done("already complete")]);
    await using StreamFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();
    Uri location = await SubmitAsync(client, "immediate");

    Assert.Collection(await ReadEventsAsync(client, location),
      item => AssertEvent(item, "snapshot", "already complete"),
      item => AssertEvent(item, "completed", ""));
    Assert.Single(provider.Calls);
    Assert.Equal(1, provider.Disposals);
  }

  [Fact]
  public async Task Streaming_DisposeKeepsTheContinuationTokenAndResumeReplacesPartialTextBeforeNewDeltas()
  {
    ContinuationToken first = new();
    ContinuationToken second = new();
    ContinuationToken third = new();
    using ScriptedClient provider = new([ContinuesWith(first)],
      [ContinuesWith(second, "saved even if delivery was lost"), ContinuesWith(third, "must not be read")],
      [ContinuesWith(third, " + remaining"), Done()]);
    StreamingResponse response = await ResumableResponseStream.CaptureContinuationTokenAsync(
      provider, "only one submission", TestToken);
    ResumableResponseStream responseStream = new(response);
    await using (IAsyncEnumerator<SseItem<string>> stream = responseStream.ResumeResponseStreamAsync(provider, TestToken).GetAsyncEnumerator(TestToken))
    {
      Assert.True(await stream.MoveNextAsync());
      AssertEvent(stream.Current, "snapshot", "");
      Assert.True(await stream.MoveNextAsync());
      AssertEvent(stream.Current, "message", "saved even if delivery was lost");
      Assert.False(responseStream.Response.IsCompleted);
    }

    Assert.Equal(2, provider.Disposals);
    List<SseItem<string>> resumed = await CollectAsync(responseStream.ResumeResponseStreamAsync(provider, TestToken));
    Assert.Collection(resumed,
      item => AssertEvent(item, "snapshot", "saved even if delivery was lost"),
      item => AssertEvent(item, "message", " + remaining"),
      item => AssertEvent(item, "completed", ""));
    Assert.True(responseStream.Response.IsCompleted);
    Assert.Equal(3, provider.Calls.Count);
    AssertResume(provider.Calls[1], first);
    AssertResume(provider.Calls[2], second);
    Assert.Equal(3, provider.Disposals);
  }

  [Fact]
  public async Task Streaming_CancellationStopsTheListenerButRetainsProviderStateForResume()
  {
    ContinuationToken first = new();
    ContinuationToken next = new();
    using ScriptedClient provider = new([ContinuesWith(first)],
      [ContinuesWith(next, "first"), ContinuesWith(next, "not delivered")], [Done(" rest")]);
    StreamingResponse response = await ResumableResponseStream.CaptureContinuationTokenAsync(
      provider, "cancel listener", TestToken);
    ResumableResponseStream responseStream = new(response);
    using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
    await using (IAsyncEnumerator<SseItem<string>> stream = responseStream.ResumeResponseStreamAsync(provider, cancellation.Token).GetAsyncEnumerator(TestToken))
    {
      Assert.True(await stream.MoveNextAsync());
      Assert.True(await stream.MoveNextAsync());
      cancellation.Cancel();
      Assert.False(await stream.MoveNextAsync());
    }

    Assert.False(responseStream.Response.IsCompleted);
    Assert.True(provider.Calls[1].CancellationToken.IsCancellationRequested);
    Assert.Equal(2, provider.Disposals);
    List<SseItem<string>> resumed = await CollectAsync(responseStream.ResumeResponseStreamAsync(provider, TestToken));
    Assert.Collection(resumed,
      item => AssertEvent(item, "snapshot", "first"),
      item => AssertEvent(item, "message", " rest"),
      item => AssertEvent(item, "completed", ""));
    AssertResume(provider.Calls[2], next);
  }

  [Fact]
  public async Task Streaming_DoesNotPublishTextWithoutAContinuationTokenOrTreatAnUnconfirmedEndAsCompleted()
  {
    ContinuationToken first = new();
    using ScriptedClient provider = new([ContinuesWith(first)],
      [new(ChatRole.Assistant, "without continuation token")], [Done("recovered")]);
    StreamingResponse response = await ResumableResponseStream.CaptureContinuationTokenAsync(
      provider, "retain cursor", TestToken);
    ResumableResponseStream responseStream = new(response);
    await using (IAsyncEnumerator<SseItem<string>> stream = responseStream.ResumeResponseStreamAsync(provider, TestToken).GetAsyncEnumerator(TestToken))
    {
      Assert.True(await stream.MoveNextAsync());
      AssertEvent(stream.Current, "snapshot", "");
      await Assert.ThrowsAsync<InvalidOperationException>(() => stream.MoveNextAsync().AsTask());
    }

    Assert.False(responseStream.Response.IsCompleted);
    Assert.Collection(await CollectAsync(responseStream.ResumeResponseStreamAsync(provider, TestToken)),
      item => AssertEvent(item, "snapshot", ""),
      item => AssertEvent(item, "message", "recovered"),
      item => AssertEvent(item, "completed", ""));
    AssertResume(provider.Calls[2], first);
  }

  [Theory]
  [InlineData("/background", 400)]
  [InlineData("/background?message=%20", 400)]
  public async Task Streaming_MissingOrBlankInputDoesNotCallTheProvider(string path, int status)
  {
    using ScriptedClient provider = new();
    await using StreamFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsync(path, null, TestToken);
    Assert.Equal(status, (int)response.StatusCode);
    Assert.Null(response.Headers.Location);
    Assert.Empty(provider.Calls);
  }

  [Fact]
  public async Task Streaming_UnknownJobReturns404AndOpenApiDescribesSse()
  {
    using ScriptedClient provider = new();
    await using StreamFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage missing = await client.GetAsync("/background/unknown/stream", TestToken);
    Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    Assert.Empty(provider.Calls);
    using HttpResponseMessage response = await client.GetAsync("/openapi/v1.json", TestToken);
    JsonElement document = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestToken);
    JsonElement submit = document.GetProperty("paths").GetProperty("/background").GetProperty("post");
    JsonElement[] parameters = [.. submit.GetProperty("parameters").EnumerateArray()];
    Assert.Equal("message", Assert.Single(parameters).GetProperty("name").GetString());
    Assert.All(parameters, parameter =>
    {
      Assert.Equal("query", parameter.GetProperty("in").GetString());
      Assert.True(parameter.GetProperty("required").GetBoolean());
      Assert.False(parameter.GetProperty("schema").TryGetProperty("default", out _));
    });
    Assert.True(submit.GetProperty("responses").TryGetProperty("202", out _));
    JsonElement operation = document.GetProperty("paths").GetProperty("/background/{id}/stream").GetProperty("get");
    Assert.True(operation.GetProperty("responses").GetProperty("200").GetProperty("content").TryGetProperty("text/event-stream", out _));
    Assert.True(operation.GetProperty("responses").TryGetProperty("404", out _));
  }

  [Fact]
  public async Task OpenAiAdapter_ResumesWithTheSavedSequenceWithoutSendingAnotherCreateRequest()
  {
    using ScriptedTransport handler = new();
    using HttpClient http = new(handler);
#pragma warning disable OPENAI001 // Exercise the installed Responses adapter against offline HTTP fixtures.
    using IChatClient provider = new OpenAIClient(new ApiKeyCredential("offline-key-not-real"), new OpenAIClientOptions
    {
      Endpoint = new Uri("https://offline.invalid/v1"),
      Transport = new HttpClientPipelineTransport(http)
    }).GetResponsesClient().AsIChatClient("offline-model");
#pragma warning restore OPENAI001
    StreamingResponse response = await ResumableResponseStream.CaptureContinuationTokenAsync(
      provider, "create exactly once", TestToken);
    ResumableResponseStream responseStream = new(response);
    await using (IAsyncEnumerator<SseItem<string>> stream = responseStream.ResumeResponseStreamAsync(provider, TestToken).GetAsyncEnumerator(TestToken))
    {
      Assert.True(await stream.MoveNextAsync());
      AssertEvent(stream.Current, "snapshot", "");
      Assert.True(await stream.MoveNextAsync());
      AssertEvent(stream.Current, "message", "hello ");
    }

    Assert.Collection(await CollectAsync(responseStream.ResumeResponseStreamAsync(provider, TestToken)),
      item => AssertEvent(item, "snapshot", "hello "),
      item => AssertEvent(item, "message", "world"),
      item => AssertEvent(item, "completed", ""));
    Assert.Equal(3, handler.Requests.Count);
    Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
    using JsonDocument body = JsonDocument.Parse(handler.Requests[0].Body!);
    Assert.True(body.RootElement.GetProperty("background").GetBoolean());
    Assert.True(body.RootElement.GetProperty("stream").GetBoolean());
    Assert.Contains("create exactly once", handler.Requests[0].Body!);
    Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
    Assert.Contains("/responses/resp_offline", handler.Requests[1].Uri.AbsolutePath);
    Assert.Contains("starting_after=0", handler.Requests[1].Uri.Query);
    Assert.Equal(HttpMethod.Get, handler.Requests[2].Method);
    Assert.Contains("starting_after=1", handler.Requests[2].Uri.Query);
    Assert.True(responseStream.Response.IsCompleted);
  }

  private sealed class ScriptedTransport : HttpMessageHandler
  {
    public List<(HttpMethod Method, Uri Uri, string? Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      Requests.Add((request.Method, request.RequestUri!, request.Content is null
        ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
      string events = Requests.Count switch
      {
        1 => Event("response.created", """
          {"type":"response.created","sequence_number":0,"response":{"id":"resp_offline","object":"response","created_at":1,"status":"in_progress","background":true,"model":"offline-model","output":[]}}
          """),
        2 => Event("response.output_text.delta", """
          {"type":"response.output_text.delta","sequence_number":1,"item_id":"msg_offline","output_index":0,"content_index":0,"delta":"hello "}
          """),
        3 => Event("response.output_text.delta", """
          {"type":"response.output_text.delta","sequence_number":2,"item_id":"msg_offline","output_index":0,"content_index":0,"delta":"world"}
          """) + Event("response.completed", """
          {"type":"response.completed","sequence_number":3,"response":{"id":"resp_offline","object":"response","created_at":1,"status":"completed","background":true,"model":"offline-model","output":[]}}
          """),
        _ => throw new InvalidOperationException("Unexpected transport request.")
      };
      return new HttpResponseMessage(HttpStatusCode.OK)
      {
        Content = new StringContent(events, System.Text.Encoding.UTF8, "text/event-stream")
      };
    }

    private static string Event(string type, string json) => $"event: {type}\ndata: {json}\n\n";
  }

  private static ChatResponseUpdate ContinuesWith(ResponseContinuationToken token, string text = "") =>
    new(ChatRole.Assistant, text) { ContinuationToken = token };

  private static ChatResponseUpdate Done(string text = "") => new(ChatRole.Assistant, text) { FinishReason = ChatFinishReason.Stop };

  private static void AssertResume(StreamCall call, ResponseContinuationToken token)
  {
    Assert.Empty(call.Messages);
    Assert.Same(token, call.Options!.ContinuationToken);
    Assert.True(call.Options.AllowBackgroundResponses);
    Assert.True(call.CancellationToken.CanBeCanceled);
  }

  private static void AssertEvent(SseItem<string> item, string type, string text)
  {
    Assert.Equal(type, item.EventType);
    Assert.Equal(text, item.Data);
  }

  private static async Task<Uri> SubmitAsync(HttpClient client, string message)
  {
    using HttpResponseMessage response = await client.PostAsync(
      $"/background?message={Uri.EscapeDataString(message)}", null, TestToken);
    Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    JsonElement json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestToken);
    Assert.Equal("id", Assert.Single(json.EnumerateObject()).Name);
    Uri location = Assert.IsType<Uri>(response.Headers.Location);
    Assert.Equal($"/background/{json.GetProperty("id").GetString()}/stream", location.OriginalString);
    return location;
  }

  private static async Task<List<SseItem<string>>> ReadEventsAsync(HttpClient client, Uri location)
  {
    using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
    timeout.CancelAfter(TestTimeout);
    using HttpResponseMessage response = await client.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
    await using Stream body = await response.Content.ReadAsStreamAsync(timeout.Token);
    return await CollectAsync(SseParser.Create(body).EnumerateAsync(timeout.Token));
  }

  private static async Task<List<SseItem<string>>> CollectAsync(IAsyncEnumerable<SseItem<string>> stream)
  {
    List<SseItem<string>> result = [];
    await foreach (SseItem<string> item in stream) result.Add(item);
    return result;
  }

  private sealed class ContinuationToken : ResponseContinuationToken;
  private sealed record StreamCall(ChatMessage[] Messages, ChatOptions? Options, CancellationToken CancellationToken);

  private sealed class ScriptedClient(params ChatResponseUpdate[][] scripts) : IChatClient
  {
    public List<StreamCall> Calls { get; } = [];
    public int Disposals { get; private set; }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages, ChatOptions? options = null,
      [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
      int index = Calls.Count;
      Calls.Add(new([.. messages], options, cancellationToken));
      Assert.True(index < scripts.Length, "Unexpected provider call.");
      try
      {
        foreach (ChatResponseUpdate update in scripts[index])
        {
          cancellationToken.ThrowIfCancellationRequested();
          await Task.CompletedTask;
          yield return update;
        }
      }
      finally
      {
        Disposals++;
      }
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
      CancellationToken cancellationToken = default) => throw new InvalidOperationException("Streaming must not create a non-streaming provider response.");
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
  }

  private sealed class StreamFactory(IChatClient client)
    : WebApplicationFactory<BackgroundResponseStreaming.Program>
  {
    public const string DummyApiKey = "offline-key-not-real";
    public const string ModelId = "offline-model";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.Sources.Clear();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["OpenAI:ApiKey"] = DummyApiKey,
          ["OpenAI:ModelId"] = ModelId
        });
      });
      builder.ConfigureTestServices(services =>
      {
        services.RemoveAll<IChatClient>();
        services.AddChatClient(_ => client);
      });
    }
  }
}
