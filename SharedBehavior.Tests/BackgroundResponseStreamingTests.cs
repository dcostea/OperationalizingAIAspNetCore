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
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenAI;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class BackgroundResponseStreamingTests
{
  private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
  private static readonly FakeBackgroundChatClientOptions FakeOptions = new(6000, 12);
  private static CancellationToken TestToken => TestContext.Current.CancellationToken;

  [Theory]
  [InlineData("Fake")]
  [InlineData("oPeNaI")]
  public async Task Streaming_AcceptsThenResumesTheOriginalProviderAndRemovesTheCompletedJob(string providerName)
  {
    CheckpointToken first = new();
    CheckpointToken next = new();
    using ScriptedClient provider = new([Checkpoint(first, "initial "), Checkpoint(new CheckpointToken(), "must not be read")],
      [Checkpoint(next, "line one\nline two 🚀"), Done()]);
    using ScriptedClient unused = new();
    bool fake = providerName == "Fake";
    await using StreamFactory factory = new(fake ? provider : unused, fake ? unused : provider);
    using HttpClient client = factory.CreateClient();

    Uri location = await SubmitAsync(client, providerName, "original prompt");
    StreamCall submission = Assert.Single(provider.Calls);
    Assert.Equal("original prompt", Assert.Single(submission.Messages).Text);
    Assert.True(submission.Options!.AllowBackgroundResponses);
    Assert.Null(submission.Options.ContinuationToken);
    Assert.Equal(1, provider.Disposals);

    List<SseItem<string>> events = await ReadEventsAsync(client,
      new Uri($"{location}?provider={(fake ? "OpenAI" : "Fake")}", UriKind.Relative));
    Assert.Collection(events,
      item => AssertEvent(item, "snapshot", "initial "),
      item => AssertEvent(item, "message", "line one\nline two 🚀"),
      item => AssertEvent(item, "completed", ""));
    Assert.Equal(2, provider.Calls.Count);
    AssertResume(provider.Calls[1], first);
    Assert.Empty(unused.Calls);

    using HttpResponseMessage removed = await client.GetAsync(location, TestToken);
    Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
    Assert.Equal(2, provider.Calls.Count);
    Assert.Equal(2, provider.Disposals);
    Assert.Empty(unused.Calls);
  }

  [Fact]
  public async Task Streaming_ImmediatelyCompletedSubmissionReturnsOnlyTheLocalResult()
  {
    using ScriptedClient provider = new([Done("already complete")]);
    await using StreamFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();
    Uri location = await SubmitAsync(client, "Fake", "immediate");

    Assert.Collection(await ReadEventsAsync(client, location),
      item => AssertEvent(item, "snapshot", "already complete"),
      item => AssertEvent(item, "completed", ""));
    Assert.Single(provider.Calls);
    Assert.Equal(1, provider.Disposals);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task Streaming_CompletionFollowedByProviderFailureKeepsPreviousCheckpoint(bool failureOnDisposal)
  {
    CheckpointToken first = new();
    using ScriptedClient provider = new([Checkpoint(first, "saved")], [Done(" unconfirmed")], [Done(" recovered")])
    {
      FailAtEndOfCall = 1,
      FailureOnDisposal = failureOnDisposal
    };
    BackgroundStreamJob job = new(11, "FAKE");
    await job.StartAsync(provider, "confirm completion", TestToken);
    await using (IAsyncEnumerator<SseItem<string>> stream = job.ReadAsync(provider, NullLogger.Instance, TestToken).GetAsyncEnumerator(TestToken))
    {
      Assert.True(await stream.MoveNextAsync());
      AssertEvent(stream.Current, "snapshot", "saved");
      await Assert.ThrowsAsync<InvalidOperationException>(() => stream.MoveNextAsync().AsTask());
    }

    Assert.False(job.IsCompleted);
    Assert.Equal(2, provider.Disposals);
    Assert.Collection(await CollectAsync(job.ReadAsync(provider, NullLogger.Instance, TestToken)),
      item => AssertEvent(item, "snapshot", "saved"),
      item => AssertEvent(item, "message", " recovered"),
      item => AssertEvent(item, "completed", ""));
    Assert.True(job.IsCompleted);
    Assert.Equal(3, provider.Calls.Count);
    AssertResume(provider.Calls[2], first);
  }

  [Theory]
  [InlineData(false, false)]
  [InlineData(true, false)]
  [InlineData(false, true)]
  [InlineData(true, true)]
  public async Task Streaming_ImmediatelyCompletedSubmissionMustFinishNormally(bool failureOnDisposal, bool development)
  {
    using ScriptedClient provider = new([Done("unconfirmed")])
    {
      FailAtEndOfCall = 0,
      FailureOnDisposal = failureOnDisposal
    };
    await using StreamFactory factory = new(provider, development: development);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsync("/background?message=test&provider=Fake", null, TestToken);

    Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestToken);
    Assert.Equal(500, problem.GetProperty("status").GetInt32());
    Assert.Null(response.Headers.Location);
    Assert.Single(provider.Calls);
    Assert.Equal(1, provider.Disposals);
  }

  [Fact]
  public async Task Streaming_DisposeKeepsTheCheckpointAndResumeReplacesPartialTextBeforeNewDeltas()
  {
    CheckpointToken first = new();
    CheckpointToken second = new();
    CheckpointToken third = new();
    using ScriptedClient provider = new([Checkpoint(first)],
      [Checkpoint(second, "saved even if delivery was lost"), Checkpoint(third, "must not be read")],
      [Checkpoint(third, " + remaining"), Done()]);
    BackgroundStreamJob job = new(7, "FAKE");
    await job.StartAsync(provider, "only one submission", TestToken);
    await using (IAsyncEnumerator<SseItem<string>> stream = job.ReadAsync(provider, NullLogger.Instance, TestToken).GetAsyncEnumerator(TestToken))
    {
      Assert.True(await stream.MoveNextAsync());
      AssertEvent(stream.Current, "snapshot", "");
      Assert.True(await stream.MoveNextAsync());
      AssertEvent(stream.Current, "message", "saved even if delivery was lost");
      Assert.False(job.IsCompleted);
    }

    Assert.Equal(2, provider.Disposals);
    List<SseItem<string>> resumed = await CollectAsync(job.ReadAsync(provider, NullLogger.Instance, TestToken));
    Assert.Collection(resumed,
      item => AssertEvent(item, "snapshot", "saved even if delivery was lost"),
      item => AssertEvent(item, "message", " + remaining"),
      item => AssertEvent(item, "completed", ""));
    Assert.True(job.IsCompleted);
    Assert.Equal(3, provider.Calls.Count);
    AssertResume(provider.Calls[1], first);
    AssertResume(provider.Calls[2], second);
    Assert.Equal(3, provider.Disposals);
  }

  [Fact]
  public async Task Streaming_CancellationStopsTheListenerButRetainsProviderStateForResume()
  {
    CheckpointToken first = new();
    CheckpointToken next = new();
    using ScriptedClient provider = new([Checkpoint(first)],
      [Checkpoint(next, "first"), Checkpoint(next, "not delivered")], [Done(" rest")]);
    BackgroundStreamJob job = new(8, "FAKE");
    await job.StartAsync(provider, "cancel listener", TestToken);
    using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
    await using (IAsyncEnumerator<SseItem<string>> stream = job.ReadAsync(provider, NullLogger.Instance, cancellation.Token).GetAsyncEnumerator(TestToken))
    {
      Assert.True(await stream.MoveNextAsync());
      Assert.True(await stream.MoveNextAsync());
      cancellation.Cancel();
      Assert.False(await stream.MoveNextAsync());
    }

    Assert.False(job.IsCompleted);
    Assert.True(provider.Calls[1].CancellationToken.IsCancellationRequested);
    Assert.Equal(2, provider.Disposals);
    List<SseItem<string>> resumed = await CollectAsync(job.ReadAsync(provider, NullLogger.Instance, TestToken));
    Assert.Collection(resumed,
      item => AssertEvent(item, "snapshot", "first"),
      item => AssertEvent(item, "message", " rest"),
      item => AssertEvent(item, "completed", ""));
    AssertResume(provider.Calls[2], next);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task Streaming_HttpDisconnectWaitsForCleanupAndResumesTheSavedCheckpoint(bool stopUpdateReceived)
  {
    CheckpointToken first = new();
    CheckpointToken next = new();
    TaskCompletionSource listenerWaiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource cleanupStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource releaseCleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource resumeResolved = new(TaskCreationOptions.RunContinuationsAsynchronously);
    ChatResponseUpdate[] interrupted = stopUpdateReceived
      ? [Checkpoint(next, "saved"), Done(" unconfirmed")]
      : [Checkpoint(next, "saved")];
    using ScriptedClient provider = new([Checkpoint(first, "initial ")], interrupted, [Done(" rest")])
    {
      BeforeEndAsync = async (index, token) =>
      {
        if (index != 1) return;
        listenerWaiting.TrySetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, token).WaitAsync(TestTimeout, TestToken);
      },
      BeforeDisposeAsync = async (index, token) =>
      {
        if (index != 1) return;
        cleanupStarted.TrySetResult();
        await releaseCleanup.Task.WaitAsync(TestTimeout, TestToken);
      }
    };
    using ScriptedClient unused = new();
    await using StreamFactory factory = new(provider, unused, clientLifetime: ServiceLifetime.Transient,
      onResolution: count => { if (count == 3) resumeResolved.TrySetResult(); });
    using HttpClient client = factory.CreateClient();
    Uri location = await SubmitAsync(client, "Fake", "submit only once");
    using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
    timeout.CancelAfter(TestTimeout);
    using HttpResponseMessage response = await client.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
    await using Stream body = await response.Content.ReadAsStreamAsync(timeout.Token);
    await using IAsyncEnumerator<SseItem<string>> events = SseParser.Create(body).EnumerateAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);

    try
    {
      Assert.True(await events.MoveNextAsync());
      AssertEvent(events.Current, "snapshot", "initial ");
      Assert.True(await events.MoveNextAsync());
      AssertEvent(events.Current, "message", "saved");
      await listenerWaiting.Task.WaitAsync(TestTimeout, TestToken);

      // Closing the HTTP body aborts this listener, including its provider enumeration.
      response.Dispose();
      await cleanupStarted.Task.WaitAsync(TestTimeout, TestToken);
      Assert.True(provider.Calls[1].CancellationToken.IsCancellationRequested);
      Assert.Equal(1, provider.Disposals);
      Task<List<SseItem<string>>> resumed = ReadEventsAsync(client, location);
      await resumeResolved.Task.WaitAsync(TestTimeout, TestToken);
      Assert.False(resumed.IsCompleted);
      Assert.Equal(2, provider.Calls.Count);

      releaseCleanup.TrySetResult();
      Assert.Collection(await resumed.WaitAsync(TestTimeout, TestToken),
        item => AssertEvent(item, "snapshot", "initial saved"),
        item => AssertEvent(item, "message", " rest"),
        item => AssertEvent(item, "completed", ""));
    }
    finally
    {
      response.Dispose();
      releaseCleanup.TrySetResult();
    }

    Assert.Equal(3, provider.Calls.Count);
    AssertResume(provider.Calls[1], first);
    AssertResume(provider.Calls[2], next);
    Assert.Equal(3, provider.Disposals);
    Assert.Empty(unused.Calls);
    using HttpResponseMessage removed = await client.GetAsync(location, TestToken);
    Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
    Assert.Equal(3, factory.Resolutions);
  }

  [Fact]
  public async Task Streaming_CompletionRacingHttpListenerStartupUsesTheCompletedSnapshotWithoutAnotherProviderCall()
  {
    CheckpointToken first = new();
    TaskCompletionSource completionPending = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource releaseCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource waitingListenerResolved = new(TaskCreationOptions.RunContinuationsAsynchronously);
    using ScriptedClient provider = new([Checkpoint(first, "saved")], [Done(" final")])
    {
      BeforeEndAsync = async (index, token) =>
      {
        if (index != 1) return;
        completionPending.TrySetResult();
        await releaseCompletion.Task.WaitAsync(TestTimeout, token);
      }
    };
    using ScriptedClient unused = new();
    await using StreamFactory factory = new(provider, unused, clientLifetime: ServiceLifetime.Transient,
      onResolution: count => { if (count == 3) waitingListenerResolved.TrySetResult(); });
    using HttpClient client = factory.CreateClient();
    Uri location = await SubmitAsync(client, "Fake", "completion while reconnecting");
    Task<List<SseItem<string>>> active = ReadEventsAsync(client, location);

    try
    {
      await completionPending.Task.WaitAsync(TestTimeout, TestToken);
      Task<List<SseItem<string>>> waiting = ReadEventsAsync(client, location);
      await waitingListenerResolved.Task.WaitAsync(TestTimeout, TestToken);
      Assert.False(waiting.IsCompleted);
      Assert.Equal(2, provider.Calls.Count);
      releaseCompletion.TrySetResult();

      Assert.Collection(await active.WaitAsync(TestTimeout, TestToken),
        item => AssertEvent(item, "snapshot", "saved"),
        item => AssertEvent(item, "message", " final"),
        item => AssertEvent(item, "completed", ""));
      Assert.Collection(await waiting.WaitAsync(TestTimeout, TestToken),
        item => AssertEvent(item, "snapshot", "saved final"),
        item => AssertEvent(item, "completed", ""));
    }
    finally
    {
      releaseCompletion.TrySetResult();
    }

    Assert.Equal(2, provider.Calls.Count);
    AssertResume(provider.Calls[1], first);
    Assert.Equal(2, provider.Disposals);
    Assert.Empty(unused.Calls);
    using HttpResponseMessage removed = await client.GetAsync(location, TestToken);
    Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
    Assert.Equal(3, factory.Resolutions);
  }

  [Fact]
  public async Task Streaming_DoesNotPublishUncheckpointedTextOrTreatAnUnconfirmedEndAsCompleted()
  {
    CheckpointToken first = new();
    using ScriptedClient provider = new([Checkpoint(first)],
      [new(ChatRole.Assistant, "uncheckpointed")], [Done("recovered")]);
    BackgroundStreamJob job = new(9, "FAKE");
    await job.StartAsync(provider, "retain cursor", TestToken);
    await using (IAsyncEnumerator<SseItem<string>> stream = job.ReadAsync(provider, NullLogger.Instance, TestToken).GetAsyncEnumerator(TestToken))
    {
      Assert.True(await stream.MoveNextAsync());
      AssertEvent(stream.Current, "snapshot", "");
      await Assert.ThrowsAsync<InvalidOperationException>(() => stream.MoveNextAsync().AsTask());
    }

    Assert.False(job.IsCompleted);
    Assert.Collection(await CollectAsync(job.ReadAsync(provider, NullLogger.Instance, TestToken)),
      item => AssertEvent(item, "snapshot", ""),
      item => AssertEvent(item, "message", "recovered"),
      item => AssertEvent(item, "completed", ""));
    AssertResume(provider.Calls[2], first);
  }

  [Theory]
  [InlineData("empty")]
  [InlineData("length")]
  [InlineData("error")]
  public async Task Streaming_InvalidInitialResponseDoesNotReturnAnAcceptedJob(string kind)
  {
    ChatResponseUpdate[] updates = kind switch
    {
      "length" => [new() { FinishReason = ChatFinishReason.Length }],
      "error" => [new(ChatRole.Assistant, [new ErrorContent("private provider detail")])],
      _ => []
    };
    using ScriptedClient provider = new(updates);
    await using StreamFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsync("/background?message=test&provider=Fake", null, TestToken);

    Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    Assert.Null(response.Headers.Location);
    Assert.DoesNotContain("private provider detail", await response.Content.ReadAsStringAsync(TestToken));
    Assert.Single(provider.Calls);
    Assert.Equal(1, provider.Disposals);
  }

  [Fact]
  public async Task Streaming_ConcurrentListenersCannotConsumeTheSameCheckpoint()
  {
    CheckpointToken first = new();
    CheckpointToken next = new();
    using ScriptedClient provider = new([Checkpoint(first)], [Checkpoint(next, "A"), Done("B")]);
    BackgroundStreamJob job = new(10, "FAKE");
    await job.StartAsync(provider, "one listener at a time", TestToken);
    await using IAsyncEnumerator<SseItem<string>> firstListener = job.ReadAsync(provider, NullLogger.Instance, TestToken).GetAsyncEnumerator(TestToken);
    Assert.True(await firstListener.MoveNextAsync());
    using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
    await using (IAsyncEnumerator<SseItem<string>> waiting = job.ReadAsync(provider, NullLogger.Instance, cancellation.Token).GetAsyncEnumerator(TestToken))
    {
      Task<bool> waitingMove = waiting.MoveNextAsync().AsTask();
      Assert.False(waitingMove.IsCompleted);
      Assert.Single(provider.Calls);
      cancellation.Cancel();
      Assert.False(await waitingMove);
    }
    Assert.True(await firstListener.MoveNextAsync());
    AssertEvent(firstListener.Current, "message", "A");
    Assert.True(await firstListener.MoveNextAsync());
    AssertEvent(firstListener.Current, "message", "B");
    Assert.True(await firstListener.MoveNextAsync());
    AssertEvent(firstListener.Current, "completed", "");
    Assert.False(await firstListener.MoveNextAsync());
    Assert.Equal(2, provider.Calls.Count);
  }

  [Theory]
  [InlineData("/background?message=offline")]
  [InlineData("/background?provider=Fake")]
  [InlineData("/background")]
  public async Task Streaming_DevelopmentBindingErrorsReturn400WithoutResolvingClients(string url)
  {
    using ScriptedClient fake = new();
    using ScriptedClient openAi = new();
    await using StreamFactory factory = new(fake, openAi, development: true);
    using HttpClient client = factory.CreateClient();
    Assert.Equal("Development", factory.Services.GetRequiredService<IWebHostEnvironment>().EnvironmentName);
    Assert.True(factory.Services.GetRequiredService<IOptions<RouteHandlerOptions>>().Value.ThrowOnBadRequest);
    using HttpResponseMessage response = await client.PostAsync(url, null, TestToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestToken);
    Assert.Equal(400, problem.GetProperty("status").GetInt32());
    Assert.Null(response.Headers.Location);
    Assert.Equal(0, factory.Resolutions);
    Assert.Empty(fake.Calls);
    Assert.Empty(openAi.Calls);
  }

  [Theory]
  [InlineData(null, StreamFactory.ModelId)]
  [InlineData("", StreamFactory.ModelId)]
  [InlineData(" \t ", StreamFactory.ModelId)]
  [InlineData(StreamFactory.DummyApiKey, null)]
  [InlineData(StreamFactory.DummyApiKey, "")]
  [InlineData(StreamFactory.DummyApiKey, " \t ")]
  [InlineData(null, null)]
  public async Task Streaming_MissingOpenAiConfigurationReturns503BeforeResolvingEitherClient(string? apiKey, string? modelId)
  {
    using ScriptedClient fake = new();
    using ScriptedClient openAi = new();
    await using StreamFactory factory = new(fake, openAi, apiKey: apiKey, modelId: modelId);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsync("/background?message=test&provider=oPeNaI", null, TestToken);

    Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestToken);
    Assert.Equal(503, problem.GetProperty("status").GetInt32());
    Assert.Equal("OpenAI is not configured", problem.GetProperty("title").GetString());
    Assert.Equal("Configure OpenAI:ApiKey and OpenAI:ModelId on the server, then restart the app.",
      problem.GetProperty("detail").GetString());
    Assert.DoesNotContain(StreamFactory.DummyApiKey, problem.GetRawText());
    Assert.DoesNotContain(StreamFactory.ModelId, problem.GetRawText());
    Assert.Null(response.Headers.Location);
    Assert.Empty(fake.Calls);
    Assert.Empty(openAi.Calls);
    Assert.Equal(0, factory.Resolutions);
  }

  [Theory]
  [InlineData(null, null)]
  [InlineData("", "")]
  [InlineData(" \t ", " \t ")]
  public async Task Streaming_FakeCompletesWithoutOpenAiConfiguration(string? apiKey, string? modelId)
  {
    ManualClock clock = new();
    using FakeBackgroundStreamingChatClient fake = new(FakeOptions, clock);
    using ScriptedClient openAi = new();
    await using StreamFactory factory = new(fake, openAi, apiKey: apiKey, modelId: modelId);
    using HttpClient client = factory.CreateClient();
    Uri location = await SubmitAsync(client, "Fake", "no OpenAI settings needed");
    clock.Advance(TimeSpan.FromSeconds(6));

    List<SseItem<string>> events = await ReadEventsAsync(client, location);
    AssertEvent(events[0], "snapshot", "");
    AssertEvent(events[^1], "completed", "");
    Assert.Equal("Fake background streaming response.\n\nYour prompt: no OpenAI settings needed\n\n"
      + "Stopping the listener does not cancel this job. Resume uses the same response and its saved position.",
      string.Concat(events.Where(item => item.EventType == "message").Select(item => item.Data)));
    using HttpResponseMessage removed = await client.GetAsync(location, TestToken);
    Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
    Assert.Empty(openAi.Calls);
    Assert.Equal(1, factory.Resolutions);
  }

  [Theory]
  [InlineData("/background?message=test", 400)]
  [InlineData("/background?provider=Fake", 400)]
  [InlineData("/background?message=test&provider=unknown", 400)]
  [InlineData("/background?message=%20&provider=Fake", 400)]
  public async Task Streaming_InvalidSelectionDoesNotResolveOrCallAProvider(string path, int status)
  {
    using ScriptedClient provider = new();
    await using StreamFactory factory = new(provider, configuredOpenAi: false);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsync(path, null, TestToken);
    Assert.Equal(status, (int)response.StatusCode);
    Assert.Null(response.Headers.Location);
    Assert.Empty(provider.Calls);
    Assert.Equal(0, factory.Resolutions);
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
    Assert.Equal(new[] { "message", "provider" }, parameters.Select(parameter => parameter.GetProperty("name").GetString())
      .OrderBy(name => name, StringComparer.Ordinal));
    Assert.All(parameters, parameter =>
    {
      Assert.Equal("query", parameter.GetProperty("in").GetString());
      Assert.True(parameter.GetProperty("required").GetBoolean());
      Assert.False(parameter.GetProperty("schema").TryGetProperty("default", out _));
    });
    Assert.True(submit.GetProperty("responses").TryGetProperty("202", out _));
    Assert.True(submit.GetProperty("responses").GetProperty("503").GetProperty("content")
      .TryGetProperty("application/problem+json", out _));
    JsonElement operation = document.GetProperty("paths").GetProperty("/background/{id}/stream").GetProperty("get");
    Assert.True(operation.GetProperty("responses").GetProperty("200").GetProperty("content").TryGetProperty("text/event-stream", out _));
    Assert.True(operation.GetProperty("responses").TryGetProperty("404", out _));
    Assert.Equal(0, factory.Resolutions);
  }

  [Fact]
  public async Task FakeStream_ProgressDependsOnTimeAndResumeUsesItsOriginalTextAndOffset()
  {
    ManualClock clock = new();
    using FakeBackgroundStreamingChatClient provider = new(FakeOptions, clock);
    ResponseContinuationToken initial;
    await using (IAsyncEnumerator<ChatResponseUpdate> creation = provider.GetStreamingResponseAsync(
      [new(ChatRole.User, "original")], new() { AllowBackgroundResponses = true }, TestToken).GetAsyncEnumerator(TestToken))
    {
      Assert.True(await creation.MoveNextAsync());
      initial = Assert.IsAssignableFrom<ResponseContinuationToken>(creation.Current.ContinuationToken);
      Assert.Empty(creation.Current.Text);
    }
    clock.Advance(TimeSpan.FromSeconds(3));
    ResponseContinuationToken checkpoint;
    string firstText;
    await using (IAsyncEnumerator<ChatResponseUpdate> first = provider.GetStreamingResponseAsync(
      [], new() { AllowBackgroundResponses = true, ContinuationToken = initial }, TestToken).GetAsyncEnumerator(TestToken))
    {
      Assert.True(await first.MoveNextAsync());
      firstText = first.Current.Text;
      Assert.Equal("Fake backgro", firstText);
      checkpoint = Assert.IsAssignableFrom<ResponseContinuationToken>(first.Current.ContinuationToken);
      Assert.NotSame(initial, checkpoint);
    }

    clock.Advance(TimeSpan.FromSeconds(3));
    List<ChatResponseUpdate> remainder = [];
    await foreach (ChatResponseUpdate item in provider.GetStreamingResponseAsync(
      [], new() { AllowBackgroundResponses = true, ContinuationToken = checkpoint }, TestToken)) remainder.Add(item);
    Assert.All(remainder.Take(remainder.Count - 1), item => Assert.NotNull(item.ContinuationToken));
    Assert.Equal(ChatFinishReason.Stop, remainder[^1].FinishReason);
    Assert.Null(remainder[^1].ContinuationToken);
    string text = firstText + string.Concat(remainder.Select(item => item.Text));
    Assert.Equal("Fake background streaming response.\n\nYour prompt: original\n\n"
      + "Stopping the listener does not cancel this job. Resume uses the same response and its saved position.", text);
  }

  [Fact]
  public async Task FakeStreaming_DoesNotSplitASurrogatePairAcrossSseEvents()
  {
    const string Prefix = "Fake background streaming response.\n\nYour prompt: ";
    string prompt = new string('x', (11 - Prefix.Length % 12 + 12) % 12) + "🚀 crosses a chunk boundary";
    ManualClock clock = new();
    using FakeBackgroundStreamingChatClient provider = new(FakeOptions, clock);
    await using StreamFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();
    Uri location = await SubmitAsync(client, "Fake", prompt);
    clock.Advance(TimeSpan.FromSeconds(6));

    List<SseItem<string>> events = await ReadEventsAsync(client, location);
    string text = string.Concat(events.Where(item => item.EventType == "message").Select(item => item.Data));
    Assert.Equal(Prefix + prompt + "\n\nStopping the listener does not cancel this job. Resume uses the same response and its saved position.", text);
    Assert.DoesNotContain("\uFFFD", text);
    AssertEvent(events[^1], "completed", "");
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
    BackgroundStreamJob job = new(11, "OPENAI");
    await job.StartAsync(provider, "create exactly once", TestToken);
    await using (IAsyncEnumerator<SseItem<string>> stream = job.ReadAsync(provider, NullLogger.Instance, TestToken).GetAsyncEnumerator(TestToken))
    {
      Assert.True(await stream.MoveNextAsync());
      AssertEvent(stream.Current, "snapshot", "");
      Assert.True(await stream.MoveNextAsync());
      AssertEvent(stream.Current, "message", "hello ");
    }

    Assert.Collection(await CollectAsync(job.ReadAsync(provider, NullLogger.Instance, TestToken)),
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
    Assert.True(job.IsCompleted);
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

  private static ChatResponseUpdate Checkpoint(ResponseContinuationToken token, string text = "") =>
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

  private static async Task<Uri> SubmitAsync(HttpClient client, string provider, string message)
  {
    using HttpResponseMessage response = await client.PostAsync(
      $"/background?message={Uri.EscapeDataString(message)}&provider={provider}", null, TestToken);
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

  private sealed class CheckpointToken : ResponseContinuationToken;
  private sealed record StreamCall(ChatMessage[] Messages, ChatOptions? Options, CancellationToken CancellationToken);

  private sealed class ScriptedClient(params ChatResponseUpdate[][] scripts) : IChatClient
  {
    public List<StreamCall> Calls { get; } = [];
    public int Disposals { get; private set; }
    public int? FailAtEndOfCall { get; init; }
    public bool FailureOnDisposal { get; init; }
    public Func<int, CancellationToken, Task>? BeforeEndAsync { get; init; }
    public Func<int, CancellationToken, Task>? BeforeDisposeAsync { get; init; }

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
        if (BeforeEndAsync is not null) await BeforeEndAsync(index, cancellationToken);
        if (index == FailAtEndOfCall && !FailureOnDisposal)
        {
          throw new InvalidOperationException("Provider stream failed after its updates.");
        }
      }
      finally
      {
        if (BeforeDisposeAsync is not null) await BeforeDisposeAsync(index, cancellationToken);
        Disposals++;
        if (index == FailAtEndOfCall && FailureOnDisposal)
        {
          throw new InvalidOperationException("Provider listener disposal failed.");
        }
      }
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
      CancellationToken cancellationToken = default) => throw new InvalidOperationException("Streaming must not create a non-streaming provider response.");
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
  }

  private sealed class ManualClock : TimeProvider
  {
    private DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(TimeSpan elapsed) => now += elapsed;
  }

  private sealed class StreamFactory(
    IChatClient fake,
    IChatClient? openAi = null,
    bool configuredOpenAi = true,
    string? apiKey = StreamFactory.DummyApiKey,
    string? modelId = StreamFactory.ModelId,
    ServiceLifetime clientLifetime = ServiceLifetime.Singleton,
    Action<int>? onResolution = null,
    bool development = false)
    : WebApplicationFactory<BackgroundResponseStreaming.Program>
  {
    public const string DummyApiKey = "offline-key-not-real";
    public const string ModelId = "offline-model";
    private int resolutions;
    public int Resolutions => Volatile.Read(ref resolutions);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment(development ? "Development" : "Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.Sources.Clear();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["FakeChatClientOptions:CompletionDelayMs"] = "6000",
          ["FakeChatClientOptions:StreamingChunkSize"] = "12",
          ["OpenAI:ApiKey"] = configuredOpenAi ? apiKey : null,
          ["OpenAI:ModelId"] = configuredOpenAi ? modelId : null
        });
      });
      builder.ConfigureTestServices(services =>
      {
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = development);
        services.RemoveAllKeyed<IChatClient>("FAKE");
        services.AddKeyedChatClient("FAKE", _ =>
        {
          int count = Interlocked.Increment(ref resolutions);
          onResolution?.Invoke(count);
          return fake;
        }, clientLifetime);
        services.RemoveAllKeyed<IChatClient>("OPENAI");
        services.AddKeyedChatClient("OPENAI", _ =>
        {
          int count = Interlocked.Increment(ref resolutions);
          onResolution?.Invoke(count);
          return openAi ?? fake;
        }, clientLifetime);
      });
    }
  }
}
