using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BackgroundResponsePolling;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class BackgroundResponsePollingTests
{
  private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
  [Fact]
  public async Task Background_PreservesContinuationUntilCompletionThenRemovesTheJob()
  {
    TestContinuationToken firstToken = new();
    TestContinuationToken nextToken = new();
    using RecordingChatClient chatClient = new(
      Return(Pending(firstToken)), Return(Pending(nextToken, "partial answer")), Return(Completed("final answer")));
    await using BackgroundFactory factory = new(chatClient);
    using HttpClient client = factory.CreateClient();

    const string Message = "  preserve this prompt\nincluding & punctuation?  ";
    Uri location = await SubmitAsync(client, Message);
    AssertSubmission(Assert.Single(chatClient.Requests), Message);

    AssertPoll(await PollAsync(client, location), "InProgress", "partial answer");
    Assert.Equal(2, chatClient.Requests.Count);
    AssertPoll(await PollAsync(client, location), "Completed", "final answer");
    Assert.Equal(3, chatClient.Requests.Count);
    using HttpResponseMessage removed = await client.GetAsync(location, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);

    Assert.Collection(chatClient.Requests,
      call => AssertSubmission(call, Message),
      call => AssertContinuation(call, firstToken),
      call => AssertContinuation(call, nextToken));
  }

  [Fact]
  public async Task Background_ImmediatelyCompletedSubmissionReturnsAcceptedThenRemovesTheJob()
  {
    using RecordingChatClient chatClient = new(Return(Completed("already available")));
    await using BackgroundFactory factory = new(chatClient);
    using HttpClient client = factory.CreateClient();

    Uri location = await SubmitAsync(client, "immediate request");
    AssertPoll(await PollAsync(client, location), "Completed", "already available");
    using HttpResponseMessage removed = await client.GetAsync(location, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);

    AssertSubmission(Assert.Single(chatClient.Requests), "immediate request");
  }

  [Fact]
  public async Task Background_MissingMessageRejectsBeforeProviderWork()
  {
    using RecordingChatClient chatClient = new();
    await using BackgroundFactory factory = new(chatClient);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsync("/background", null, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Null(response.Headers.Location);
    Assert.Empty(chatClient.Requests);
  }

  [Theory]
  [InlineData("")]
  [InlineData(" \t\n ")]
  public async Task Background_EmptyMessageRejectsBeforeProviderWork(string message)
  {
    using RecordingChatClient chatClient = new();
    await using BackgroundFactory factory = new(chatClient);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsync(
      $"/background?message={Uri.EscapeDataString(message)}", null, TestContext.Current.CancellationToken);

    await AssertProblemAsync(response, HttpStatusCode.BadRequest, "A non-empty message is required.");
    Assert.Null(response.Headers.Location);
    Assert.Empty(chatClient.Requests);
  }

  [Fact]
  public async Task Background_UnknownJobReturnsNotFoundWithoutProviderWork()
  {
    using RecordingChatClient chatClient = new();
    await using BackgroundFactory factory = new(chatClient);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.GetAsync(
      "/background/00000000000000000000000000000000", TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    Assert.Empty(chatClient.Requests);
  }

  [Fact]
  public async Task Background_CancelledHttpPollRetainsTheLatestContinuationTokenForResume()
  {
    TestContinuationToken first = new();
    TestContinuationToken next = new();
    TaskCompletionSource pollStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource pollStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    using RecordingChatClient chatClient = new(Return(Pending(first)), Return(Pending(next, "saved partial")), async call =>
    {
      pollStarted.TrySetResult();
      try
      {
        await Task.Delay(Timeout.InfiniteTimeSpan, call.CancellationToken)
          .WaitAsync(TestTimeout, TestContext.Current.CancellationToken);
        throw new InvalidOperationException("The cancelled poll must not complete.");
      }
      finally
      {
        pollStopped.TrySetResult();
      }
    }, Return(Completed("resumed final answer")));
    await using BackgroundFactory factory = new(chatClient);
    using HttpClient client = factory.CreateClient();
    Uri location = await SubmitAsync(client, "resume after a disconnected check");
    AssertPoll(await PollAsync(client, location), "InProgress", "saved partial");
    using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    cancellation.CancelAfter(TestTimeout);
    Task<HttpResponseMessage> cancelledPoll = client.GetAsync(location, cancellation.Token);

    try
    {
      await pollStarted.Task.WaitAsync(TestTimeout, TestContext.Current.CancellationToken);
      cancellation.Cancel();
      await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
      {
        using HttpResponseMessage unexpected = await cancelledPoll.WaitAsync(TestTimeout, TestContext.Current.CancellationToken);
      });
      await pollStopped.Task.WaitAsync(TestTimeout, TestContext.Current.CancellationToken);
    }
    finally
    {
      cancellation.Cancel();
    }

    AssertPoll(await PollAsync(client, location), "Completed", "resumed final answer");
    using HttpResponseMessage removed = await client.GetAsync(location, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
    Assert.Collection(chatClient.Requests,
      call => AssertSubmission(call, "resume after a disconnected check"),
      call => AssertContinuation(call, first),
      call =>
      {
        AssertContinuation(call, next);
        Assert.True(call.CancellationToken.IsCancellationRequested);
      },
      call => AssertContinuation(call, next));
  }

  [Fact]
  public async Task Background_LateInProgressPollCannotOverwriteAnAlreadyCompletedSnapshot()
  {
    TestContinuationToken originalToken = new();
    TestContinuationToken staleToken = new();
    TaskCompletionSource stalePollStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource releaseStalePoll = new(TaskCreationOptions.RunContinuationsAsynchronously);
    using RecordingChatClient chatClient = new(Return(Pending(originalToken)), async call =>
    {
      stalePollStarted.TrySetResult();
      await releaseStalePoll.Task.WaitAsync(TestTimeout, call.CancellationToken);
      return Pending(staleToken, "stale partial answer");
    }, Return(Completed("winning completed answer")));
    await using BackgroundFactory factory = new(chatClient);
    using HttpClient client = factory.CreateClient();
    Uri location = await SubmitAsync(client, "concurrent checks");
    Task<HttpResponseMessage>? stalePoll = null;

    try
    {
      stalePoll = client.GetAsync(location, TestContext.Current.CancellationToken);
      await stalePollStarted.Task.WaitAsync(TestTimeout, TestContext.Current.CancellationToken);
      Assert.False(stalePoll.IsCompleted);
      Assert.Equal(2, chatClient.Requests.Count);

      AssertPoll(await PollAsync(client, location), "Completed", "winning completed answer");
      Assert.False(stalePoll.IsCompleted);
      releaseStalePoll.SetResult();
      using HttpResponseMessage staleResponse = await stalePoll.WaitAsync(
        TestTimeout, TestContext.Current.CancellationToken);
      Assert.Equal(HttpStatusCode.Gone, staleResponse.StatusCode);
      stalePoll = null;
      using HttpResponseMessage removed = await client.GetAsync(location, TestContext.Current.CancellationToken);
      Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
      Assert.Collection(chatClient.Requests,
        call => AssertSubmission(call, "concurrent checks"),
        call => AssertContinuation(call, originalToken), call => AssertContinuation(call, originalToken));
    }
    finally
    {
      releaseStalePoll.TrySetResult();
      if (stalePoll is not null)
      {
        await stalePoll.WaitAsync(TestTimeout, TestContext.Current.CancellationToken);
      }
    }
  }

  [Fact]
  public async Task OpenApi_BackgroundRequiresAnExplicitMessage()
  {
    using RecordingChatClient chatClient = new();
    await using BackgroundFactory factory = new(chatClient);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
    JsonElement document = await ReadJsonAsync(response, HttpStatusCode.OK);
    JsonElement paths = document.GetProperty("paths");
    JsonElement submit = paths.GetProperty("/background").GetProperty("post");
    JsonElement[] parameters = [.. submit.GetProperty("parameters").EnumerateArray()];

    JsonElement message = Assert.Single(parameters);
    Assert.Equal("message", message.GetProperty("name").GetString());
    Assert.Equal("query", message.GetProperty("in").GetString());
    Assert.True(message.GetProperty("required").GetBoolean());
    Assert.Equal("string", message.GetProperty("schema").GetProperty("type").GetString());
    Assert.False(message.GetProperty("schema").TryGetProperty("default", out _));
    Assert.True(submit.GetProperty("responses").TryGetProperty("202", out _));
    Assert.True(submit.GetProperty("responses").GetProperty("400").GetProperty("content")
      .TryGetProperty("application/problem+json", out _));
    JsonElement poll = paths.GetProperty("/background/{id}").GetProperty("get");
    JsonElement id = Assert.Single(poll.GetProperty("parameters").EnumerateArray());
    Assert.Equal("id", id.GetProperty("name").GetString());
    Assert.Equal("path", id.GetProperty("in").GetString());
    Assert.True(id.GetProperty("required").GetBoolean());
    Assert.True(poll.GetProperty("responses").TryGetProperty("200", out _));
    Assert.True(poll.GetProperty("responses").TryGetProperty("404", out _));
    Assert.True(poll.GetProperty("responses").TryGetProperty("410", out _));
    Assert.False(paths.GetProperty("/background/{id}").TryGetProperty("delete", out _));
    Assert.DoesNotContain(BackgroundFactory.DummyApiKey, document.GetRawText());
    Assert.DoesNotContain(BackgroundFactory.ModelId, document.GetRawText());
    Assert.Empty(chatClient.Requests);
  }

  [Fact]
  public async Task Registration_ConstructsAnOpenAiResponsesClientWithoutSendingProviderRequests()
  {
    await using BackgroundFactory factory = new();
    IChatClient openAi = factory.Services.GetRequiredService<IChatClient>();

#pragma warning disable OPENAI001 // Verify the Responses API registration without making a paid call.
    Assert.IsAssignableFrom<OpenAI.Responses.ResponsesClient>(openAi.GetService(typeof(OpenAI.Responses.ResponsesClient)));
#pragma warning restore OPENAI001
    ChatClientMetadata metadata = Assert.IsType<ChatClientMetadata>(openAi.GetService(typeof(ChatClientMetadata)));
    Assert.Equal("openai", metadata.ProviderName, ignoreCase: true);
    Assert.Equal(BackgroundFactory.ModelId, metadata.DefaultModelId);
  }

  [Fact]
  public async Task ShippedSettings_KeepSerilogButNoCredentials()
  {
    await using BackgroundFactory factory = new();
    string contentRoot = factory.Services.GetRequiredService<IWebHostEnvironment>().ContentRootPath;
    string settingsPath = Path.Combine(contentRoot, "appsettings.json");
    using JsonDocument settings = JsonDocument.Parse(await File.ReadAllTextAsync(settingsPath, TestContext.Current.CancellationToken));

    Assert.Equal(new[] { "Serilog" }, PropertyNames(settings.RootElement));
    Assert.Equal("Information", settings.RootElement.GetProperty("Serilog").GetProperty("MinimumLevel").GetProperty("Default").GetString());
    Assert.Contains(settings.RootElement.GetProperty("Serilog").GetProperty("WriteTo").EnumerateArray(),
      sink => sink.GetProperty("Name").GetString() == "Console");
  }

  private static async Task<Uri> SubmitAsync(HttpClient client, string message)
  {
    using HttpResponseMessage response = await client.PostAsync(
      $"/background?message={Uri.EscapeDataString(message)}",
      null, TestContext.Current.CancellationToken);
    JsonElement accepted = await ReadJsonAsync(response, HttpStatusCode.Accepted);
    Assert.Equal(new[] { "id" }, PropertyNames(accepted));
    string id = Assert.IsType<string>(accepted.GetProperty("id").GetString());
    Assert.True(Guid.TryParseExact(id, "N", out Guid parsed));
    Assert.NotEqual(Guid.Empty, parsed);
    Uri location = Assert.IsType<Uri>(response.Headers.Location);
    Assert.False(location.IsAbsoluteUri);
    Assert.Equal($"/background/{id}", location.OriginalString);
    return location;
  }

  private static async Task<JsonElement> PollAsync(HttpClient client, Uri location)
  {
    using HttpResponseMessage response = await client.GetAsync(location, TestContext.Current.CancellationToken);
    JsonElement poll = await ReadJsonAsync(response, HttpStatusCode.OK);
    Assert.Equal(new[] { "status", "text" }, PropertyNames(poll));
    return poll;
  }

  private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response, HttpStatusCode status)
  {
    Assert.Equal(status, response.StatusCode);
    Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    return await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);
  }

  private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string? title = null, string? detail = null)
  {
    Assert.Equal(status, response.StatusCode);
    Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
    if (title is not null) Assert.Equal(title, problem.GetProperty("title").GetString());
    if (detail is not null) Assert.Equal(detail, problem.GetProperty("detail").GetString());
    Assert.DoesNotContain(BackgroundFactory.DummyApiKey, problem.GetRawText());
    Assert.DoesNotContain(BackgroundFactory.ModelId, problem.GetRawText());
    Assert.False(problem.TryGetProperty("continuationToken", out _));
  }

  private static void AssertPoll(JsonElement poll, string status, string text)
  {
    Assert.Equal(status, poll.GetProperty("status").GetString());
    Assert.Equal(text, poll.GetProperty("text").GetString());
  }

  private static void AssertSubmission(ChatCall call, string message)
  {
    ChatMessage actual = Assert.Single(call.Messages);
    Assert.Equal(ChatRole.User, actual.Role);
    Assert.Equal(message, actual.Text);
    ChatOptions options = Assert.IsType<ChatOptions>(call.Options);
    Assert.True(options.AllowBackgroundResponses);
    Assert.Null(options.ContinuationToken);
    Assert.True(call.CancellationToken.CanBeCanceled);
  }

  private static void AssertContinuation(ChatCall call, ResponseContinuationToken expectedToken)
  {
    Assert.Empty(call.Messages);
    ChatOptions options = Assert.IsType<ChatOptions>(call.Options);
    Assert.Same(expectedToken, options.ContinuationToken);
    Assert.Null(options.AllowBackgroundResponses);
    Assert.True(call.CancellationToken.CanBeCanceled);
  }

  private static IEnumerable<string> PropertyNames(JsonElement value) =>
    value.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal);

  private static ChatResponse Pending(ResponseContinuationToken token, string? text = null) =>
    text is null ? new() { ContinuationToken = token } : new(new ChatMessage(ChatRole.Assistant, text)) { ContinuationToken = token };

  private static ChatResponse Completed(string text) => new(new ChatMessage(ChatRole.Assistant, text));

  private static Func<ChatCall, Task<ChatResponse>> Return(ChatResponse response) => _ => Task.FromResult(response);

  private sealed class TestContinuationToken : ResponseContinuationToken;

  private sealed record ChatCall(ChatMessage[] Messages, ChatOptions? Options, CancellationToken CancellationToken);

  private sealed class RecordingChatClient(params Func<ChatCall, Task<ChatResponse>>[] responses) : IChatClient
  {
    private int nextResponse = -1;
    public ConcurrentQueue<ChatCall> Requests { get; } = new();

    public Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      ChatCall call = new([.. messages], options, cancellationToken);
      Requests.Enqueue(call);
      int index = Interlocked.Increment(ref nextResponse);
      if (index >= responses.Length) throw new InvalidOperationException("Unexpected provider call.");
      return responses[index](call);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
  }

  private sealed class BackgroundFactory(
    IChatClient? chatClient = null,
    string? apiKey = BackgroundFactory.DummyApiKey,
    string? modelId = BackgroundFactory.ModelId) : WebApplicationFactory<BackgroundResponsePolling.Program>
  {
    public const string DummyApiKey = "offline-dummy-key-not-a-real-credential";
    public const string ModelId = "offline-background-test-model";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.Sources.Clear();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["OpenAI:ApiKey"] = apiKey,
          ["OpenAI:ModelId"] = modelId
        });
      });
      builder.ConfigureTestServices(services =>
      {
        if (chatClient is not null)
        {
          services.RemoveAll<IChatClient>();
          services.AddSingleton(chatClient);
        }
      });
    }
  }
}
