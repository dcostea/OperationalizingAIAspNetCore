using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BackgroundResponsePolling;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class BackgroundResponsePollingTests
{
  private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
  private static readonly FakeBackgroundChatClientOptions FakeOptions = new(6000);

  [Theory]
  [InlineData("fAkE")]
  [InlineData("oPeNaI")]
  public async Task Background_PreservesContinuationUntilCompletionThenRemovesTheJob(string provider)
  {
    TestContinuationToken firstToken = new();
    TestContinuationToken nextToken = new();
    using RecordingChatClient selected = new(
      Return(Pending(firstToken)), Return(Pending(nextToken, "partial answer")), Return(Completed("final answer")));
    using RecordingChatClient unused = new();
    bool useFake = provider.Equals("Fake", StringComparison.OrdinalIgnoreCase);
    // Transient replacements expose every resolution, including accidental ones after completion.
    await using BackgroundFactory factory = new(useFake ? selected : unused, useFake ? unused : selected,
      clientLifetime: ServiceLifetime.Transient);
    using HttpClient client = factory.CreateClient();
    AssertNoProviderWork(factory, selected, unused);

    const string Message = "  preserve this prompt\nincluding & punctuation?  ";
    Uri location = await SubmitAsync(client, provider, Message);
    AssertSubmission(Assert.Single(selected.Requests), Message);
    Assert.Empty(unused.Requests);

    AssertPoll(await PollAsync(client, location), "InProgress", "partial answer");
    Assert.Equal(2, selected.Requests.Count);
    AssertPoll(await PollAsync(client, location), "Completed", "final answer");
    Assert.Equal(3, selected.Requests.Count);
    using HttpResponseMessage removed = await client.GetAsync(location, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);

    Assert.Collection(selected.Requests,
      call => AssertSubmission(call, Message),
      call => AssertContinuation(call, firstToken),
      call => AssertContinuation(call, nextToken));
    Assert.Empty(unused.Requests);
    Assert.Equal(useFake ? 3 : 0, factory.FakeResolutions);
    Assert.Equal(useFake ? 0 : 3, factory.OpenAiResolutions);
  }

  [Theory]
  [InlineData("Fake", "OpenAI")]
  [InlineData("OpenAI", "Fake")]
  public async Task Background_InterleavedJobsKeepTheirOriginalProviderDespiteLaterSelections(string firstProvider, string secondProvider)
  {
    TestContinuationToken firstToken = new();
    TestContinuationToken secondToken = new();
    using RecordingChatClient first = new(Return(Pending(firstToken)), Return(Completed("first result")));
    using RecordingChatClient second = new(Return(Pending(secondToken)), Return(Completed("second result")));
    bool firstIsFake = firstProvider == "Fake";
    await using BackgroundFactory factory = new(firstIsFake ? first : second, firstIsFake ? second : first);
    using HttpClient client = factory.CreateClient();

    Uri firstLocation = await SubmitAsync(client, firstProvider, "first request");
    Uri secondLocation = await SubmitAsync(client, secondProvider, "second request");
    Assert.NotEqual(firstLocation, secondLocation);
    Assert.Single(first.Requests);
    Assert.Single(second.Requests);

    AssertPoll(await PollAsync(client, new Uri($"{firstLocation}?provider={secondProvider}", UriKind.Relative)),
      "Completed", "first result");
    Assert.Equal(2, first.Requests.Count);
    Assert.Single(second.Requests);
    AssertPoll(await PollAsync(client, new Uri($"{secondLocation}?provider={firstProvider}", UriKind.Relative)),
      "Completed", "second result");
    Assert.Equal(HttpStatusCode.NotFound,
      (await client.GetAsync(firstLocation, TestContext.Current.CancellationToken)).StatusCode);
    Assert.Equal(HttpStatusCode.NotFound,
      (await client.GetAsync(secondLocation, TestContext.Current.CancellationToken)).StatusCode);

    Assert.Collection(first.Requests,
      call => AssertSubmission(call, "first request"), call => AssertContinuation(call, firstToken));
    Assert.Collection(second.Requests,
      call => AssertSubmission(call, "second request"), call => AssertContinuation(call, secondToken));
    Assert.Equal(1, factory.FakeResolutions);
    Assert.Equal(1, factory.OpenAiResolutions);
  }

  [Theory]
  [InlineData("Fake")]
  [InlineData("OpenAI")]
  public async Task Background_ImmediatelyCompletedSubmissionReturnsAcceptedThenRemovesTheJob(string provider)
  {
    using RecordingChatClient selected = new(Return(Completed("already available")));
    using RecordingChatClient unused = new();
    await using BackgroundFactory factory = new(provider == "Fake" ? selected : unused, provider == "Fake" ? unused : selected,
      clientLifetime: ServiceLifetime.Transient);
    using HttpClient client = factory.CreateClient();

    Uri location = await SubmitAsync(client, provider, "immediate request");
    AssertPoll(await PollAsync(client, location), "Completed", "already available");
    using HttpResponseMessage removed = await client.GetAsync(location, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);

    AssertSubmission(Assert.Single(selected.Requests), "immediate request");
    Assert.Empty(unused.Requests);
    Assert.Equal(provider == "Fake" ? 1 : 0, factory.FakeResolutions);
    Assert.Equal(provider == "Fake" ? 0 : 1, factory.OpenAiResolutions);
  }

  [Theory]
  [InlineData("/background?message=missing%20provider")]
  [InlineData("/background?provider=Fake")]
  [InlineData("/background?provider=OpenAI")]
  [InlineData("/background?provider=unknown")]
  [InlineData("/background")]
  public async Task Background_MissingRequiredQueryRejectsBeforeResolvingEitherClient(string url)
  {
    using RecordingChatClient fake = new();
    using RecordingChatClient openAi = new();
    await using BackgroundFactory factory = new(fake, openAi);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsync(url, null, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Null(response.Headers.Location);
    AssertNoProviderWork(factory, fake, openAi);
  }

  [Theory]
  [InlineData("/background?message=offline")]
  [InlineData("/background?provider=Fake")]
  [InlineData("/background")]
  public async Task Background_DevelopmentBindingErrorsReturn400WithoutResolvingClients(string url)
  {
    using RecordingChatClient fake = new();
    using RecordingChatClient openAi = new();
    await using BackgroundFactory factory = new(fake, openAi, development: true);
    using HttpClient client = factory.CreateClient();
    Assert.Equal("Development", factory.Services.GetRequiredService<IWebHostEnvironment>().EnvironmentName);
    Assert.True(factory.Services.GetRequiredService<IOptions<RouteHandlerOptions>>().Value.ThrowOnBadRequest);
    using HttpResponseMessage response = await client.PostAsync(url, null, TestContext.Current.CancellationToken);

    await AssertProblemAsync(response, HttpStatusCode.BadRequest);
    Assert.Null(response.Headers.Location);
    AssertNoProviderWork(factory, fake, openAi);
  }

  [Theory]
  [InlineData(null, BackgroundFactory.ModelId)]
  [InlineData("", BackgroundFactory.ModelId)]
  [InlineData(" \t ", BackgroundFactory.ModelId)]
  [InlineData(BackgroundFactory.DummyApiKey, null)]
  [InlineData(BackgroundFactory.DummyApiKey, "")]
  [InlineData(BackgroundFactory.DummyApiKey, " \t ")]
  [InlineData(null, null)]
  public async Task Background_MissingOpenAiConfigurationReturns503BeforeResolvingEitherClient(string? apiKey, string? modelId)
  {
    using RecordingChatClient fake = new();
    using RecordingChatClient openAi = new();
    await using BackgroundFactory factory = new(fake, openAi, apiKey: apiKey, modelId: modelId);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsync(
      "/background?message=test&provider=oPeNaI", null, TestContext.Current.CancellationToken);

    await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "OpenAI is not configured",
      "Configure OpenAI:ApiKey and OpenAI:ModelId on the server, then restart the app.");
    Assert.Null(response.Headers.Location);
    AssertNoProviderWork(factory, fake, openAi);
  }

  [Theory]
  [InlineData("")]
  [InlineData(" \t ")]
  [InlineData("unknown")]
  [InlineData("OPENAI-v2")]
  [InlineData(" Fake ")]
  public async Task Background_EmptyOrUnknownProviderRejectsWithoutDefaultingOrResolvingClients(string provider)
  {
    using RecordingChatClient fake = new();
    using RecordingChatClient openAi = new();
    await using BackgroundFactory factory = new(fake, openAi, apiKey: null, modelId: null);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsync(
      $"/background?message=rejected&provider={Uri.EscapeDataString(provider)}", null, TestContext.Current.CancellationToken);

    await AssertProblemAsync(response, HttpStatusCode.BadRequest, "Unknown provider");
    Assert.Null(response.Headers.Location);
    AssertNoProviderWork(factory, fake, openAi);
  }

  [Theory]
  [InlineData("", "Fake")]
  [InlineData(" \t\n ", "OpenAI")]
  public async Task Background_EmptyMessageRejectsBeforeProviderWork(string message, string provider)
  {
    using RecordingChatClient fake = new();
    using RecordingChatClient openAi = new();
    await using BackgroundFactory factory = new(fake, openAi);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsync(
      $"/background?message={Uri.EscapeDataString(message)}&provider={provider}", null, TestContext.Current.CancellationToken);

    await AssertProblemAsync(response, HttpStatusCode.BadRequest, "A non-empty message is required.");
    Assert.Null(response.Headers.Location);
    AssertNoProviderWork(factory, fake, openAi);
  }

  [Fact]
  public async Task Background_UnknownJobReturnsNotFoundWithoutProviderWork()
  {
    using RecordingChatClient fake = new();
    using RecordingChatClient openAi = new();
    await using BackgroundFactory factory = new(fake, openAi);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.GetAsync(
      "/background/00000000000000000000000000000000", TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    AssertNoProviderWork(factory, fake, openAi);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task Background_FailedPollReturnsProblemButRetainsContinuationForAnotherCheck(bool development)
  {
    TestContinuationToken token = new();
    const string FailureDetail = "private provider failure detail";
    using RecordingChatClient fake = new(Return(Pending(token)),
      _ => Task.FromException<ChatResponse>(new InvalidOperationException(FailureDetail)), Return(Completed("recovered answer")));
    using RecordingChatClient openAi = new();
    await using BackgroundFactory factory = new(fake, openAi, development: development);
    using HttpClient client = factory.CreateClient();
    Uri location = await SubmitAsync(client, "Fake", "recover this job");

    using (HttpResponseMessage failure = await client.GetAsync(location, TestContext.Current.CancellationToken))
    {
      await AssertProblemAsync(failure, HttpStatusCode.InternalServerError);
      Assert.DoesNotContain(FailureDetail, await failure.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
    Assert.Equal(2, fake.Requests.Count);
    AssertPoll(await PollAsync(client, location), "Completed", "recovered answer");
    using HttpResponseMessage removed = await client.GetAsync(location, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);

    Assert.Collection(fake.Requests,
      call => AssertSubmission(call, "recover this job"),
      call => AssertContinuation(call, token), call => AssertContinuation(call, token));
    Assert.Empty(openAi.Requests);
    Assert.Equal(1, factory.FakeResolutions);
    Assert.Equal(0, factory.OpenAiResolutions);
  }

  [Fact]
  public async Task Background_CancelledHttpPollRetainsTheLatestCheckpointForResume()
  {
    TestContinuationToken first = new();
    TestContinuationToken next = new();
    TaskCompletionSource pollStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource pollStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    using RecordingChatClient fake = new(Return(Pending(first)), Return(Pending(next, "saved partial")), async call =>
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
    using RecordingChatClient openAi = new();
    await using BackgroundFactory factory = new(fake, openAi);
    using HttpClient client = factory.CreateClient();
    Uri location = await SubmitAsync(client, "Fake", "resume after a disconnected check");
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
    Assert.Collection(fake.Requests,
      call => AssertSubmission(call, "resume after a disconnected check"),
      call => AssertContinuation(call, first),
      call =>
      {
        AssertContinuation(call, next);
        Assert.True(call.CancellationToken.IsCancellationRequested);
      },
      call => AssertContinuation(call, next));
    Assert.Empty(openAi.Requests);
    Assert.Equal(1, factory.FakeResolutions);
    Assert.Equal(0, factory.OpenAiResolutions);
  }

  [Fact]
  public async Task Background_LateInProgressPollCannotOverwriteAnAlreadyCompletedSnapshot()
  {
    TestContinuationToken originalToken = new();
    TestContinuationToken staleToken = new();
    TaskCompletionSource stalePollStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource releaseStalePoll = new(TaskCreationOptions.RunContinuationsAsynchronously);
    using RecordingChatClient fake = new(Return(Pending(originalToken)), async call =>
    {
      stalePollStarted.TrySetResult();
      await releaseStalePoll.Task.WaitAsync(TestTimeout, call.CancellationToken);
      return Pending(staleToken, "stale partial answer");
    }, Return(Completed("winning completed answer")));
    using RecordingChatClient openAi = new();
    await using BackgroundFactory factory = new(fake, openAi);
    using HttpClient client = factory.CreateClient();
    Uri location = await SubmitAsync(client, "Fake", "concurrent checks");
    Task<HttpResponseMessage>? stalePoll = null;

    try
    {
      stalePoll = client.GetAsync(location, TestContext.Current.CancellationToken);
      await stalePollStarted.Task.WaitAsync(TestTimeout, TestContext.Current.CancellationToken);
      Assert.False(stalePoll.IsCompleted);
      Assert.Equal(2, fake.Requests.Count);

      AssertPoll(await PollAsync(client, location), "Completed", "winning completed answer");
      Assert.False(stalePoll.IsCompleted);
      releaseStalePoll.SetResult();
      using HttpResponseMessage staleResponse = await stalePoll.WaitAsync(
        TestTimeout, TestContext.Current.CancellationToken);
      Assert.Equal(HttpStatusCode.Gone, staleResponse.StatusCode);
      stalePoll = null;
      using HttpResponseMessage removed = await client.GetAsync(location, TestContext.Current.CancellationToken);
      Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
      Assert.Collection(fake.Requests,
        call => AssertSubmission(call, "concurrent checks"),
        call => AssertContinuation(call, originalToken), call => AssertContinuation(call, originalToken));
      Assert.Empty(openAi.Requests);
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

  [Theory]
  [InlineData(null, null)]
  [InlineData("", "")]
  [InlineData(" \t ", " \t ")]
  public async Task Background_RealFakeCompletesWithoutOpenAiConfigurationOrIntermediatePolling(string? apiKey, string? modelId)
  {
    ManualTimeProvider clock = new();
    using FakeBackgroundPollingChatClient fake = new(FakeOptions, clock);
    using RecordingChatClient openAi = new();
    await using BackgroundFactory factory = new(fake, openAi, apiKey: apiKey, modelId: modelId);
    using HttpClient client = factory.CreateClient();
    Uri location = await SubmitAsync(client, "Fake", "no browser checks needed");

    clock.Advance(TimeSpan.FromSeconds(6));
    JsonElement completed = await PollAsync(client, location);
    Assert.Equal("Completed", completed.GetProperty("status").GetString());
    Assert.StartsWith("Fake background response completed.\n\nYour prompt: no browser checks needed\n\n",
      completed.GetProperty("text").GetString());
    using HttpResponseMessage removed = await client.GetAsync(location, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
    Assert.Equal(1, factory.FakeResolutions);
    Assert.Equal(0, factory.OpenAiResolutions);
    Assert.Empty(openAi.Requests);
  }

  [Fact]
  public async Task FakeBackground_NoPollIsNeededForTimeBasedCompletion()
  {
    ManualTimeProvider clock = new();
    using FakeBackgroundPollingChatClient fake = new(FakeOptions, clock);
    Task<ChatResponse> submission = fake.GetResponseAsync([new(ChatRole.User, "clock-driven response")],
      new() { AllowBackgroundResponses = true }, TestContext.Current.CancellationToken);
    Assert.True(submission.IsCompletedSuccessfully);
    ChatResponse accepted = await submission;
    ResponseContinuationToken token = Assert.IsAssignableFrom<ResponseContinuationToken>(accepted.ContinuationToken);
    Assert.Empty(accepted.Text);
    Assert.Empty(accepted.Messages);

    clock.Advance(TimeSpan.FromSeconds(6));
    ChatResponse completed = await fake.GetResponseAsync([], new() { ContinuationToken = token }, TestContext.Current.CancellationToken);
    AssertFakeCompleted(completed, "clock-driven response");
  }

  [Fact]
  public async Task FakeBackground_ManyFastPollsRemainPendingUntilExactlySixSeconds()
  {
    ManualTimeProvider clock = new();
    using FakeBackgroundPollingChatClient fake = new(FakeOptions, clock);
    ChatResponse accepted = await fake.GetResponseAsync([new(ChatRole.User, "do not count polls")],
      new() { AllowBackgroundResponses = true }, TestContext.Current.CancellationToken);
    ResponseContinuationToken token = Assert.IsAssignableFrom<ResponseContinuationToken>(accepted.ContinuationToken);

    for (int check = 0; check < 100; check++)
    {
      ChatResponse pending = await fake.GetResponseAsync([], new() { ContinuationToken = token }, TestContext.Current.CancellationToken);
      Assert.Same(token, pending.ContinuationToken);
      Assert.Empty(pending.Messages);
      Assert.Empty(pending.Text);
    }
    clock.Advance(TimeSpan.FromMilliseconds(5999));
    ChatResponse almostReady = await fake.GetResponseAsync([], new() { ContinuationToken = token }, TestContext.Current.CancellationToken);
    Assert.Same(token, almostReady.ContinuationToken);
    Assert.Empty(almostReady.Text);

    clock.Advance(TimeSpan.FromMilliseconds(1));
    ChatResponse completed = await fake.GetResponseAsync([], new() { ContinuationToken = token }, TestContext.Current.CancellationToken);
    AssertFakeCompleted(completed, "do not count polls");
  }

  [Fact]
  public async Task FakeBackground_IndependentJobsRetainTheirPromptsAndIndividualDeadlines()
  {
    ManualTimeProvider clock = new();
    using FakeBackgroundPollingChatClient fake = new(FakeOptions, clock);
    ChatResponse first = await fake.GetResponseAsync([new(ChatRole.User, "first job")],
      new() { AllowBackgroundResponses = true }, TestContext.Current.CancellationToken);
    ResponseContinuationToken firstToken = Assert.IsAssignableFrom<ResponseContinuationToken>(first.ContinuationToken);
    clock.Advance(TimeSpan.FromSeconds(3));
    ChatResponse second = await fake.GetResponseAsync([new(ChatRole.User, "second job")],
      new() { AllowBackgroundResponses = true }, TestContext.Current.CancellationToken);
    ResponseContinuationToken secondToken = Assert.IsAssignableFrom<ResponseContinuationToken>(second.ContinuationToken);
    Assert.NotSame(firstToken, secondToken);

    clock.Advance(TimeSpan.FromSeconds(3));
    AssertFakeCompleted(await fake.GetResponseAsync([], new() { ContinuationToken = firstToken }, TestContext.Current.CancellationToken), "first job");
    ChatResponse stillPending = await fake.GetResponseAsync([], new() { ContinuationToken = secondToken }, TestContext.Current.CancellationToken);
    Assert.Same(secondToken, stillPending.ContinuationToken);
    Assert.Empty(stillPending.Text);

    clock.Advance(TimeSpan.FromSeconds(3));
    AssertFakeCompleted(await fake.GetResponseAsync([], new() { ContinuationToken = secondToken }, TestContext.Current.CancellationToken), "second job");
    AssertFakeCompleted(await fake.GetResponseAsync([], new() { ContinuationToken = firstToken }, TestContext.Current.CancellationToken), "first job");
  }

  [Fact]
  public async Task FakeBackground_CancelledSubmissionThrowsWithTheCallersCancellationToken()
  {
    using FakeBackgroundPollingChatClient fake = new(FakeOptions, new ManualTimeProvider());
    using CancellationTokenSource cancellation = new();
    cancellation.Cancel();

    OperationCanceledException error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fake.GetResponseAsync(
      [new(ChatRole.User, "cancel before submitting")], new() { AllowBackgroundResponses = true }, cancellation.Token));

    Assert.Equal(cancellation.Token, error.CancellationToken);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(6000)]
  public async Task FakeBackground_CancelledCheckDoesNotInvalidateTheTokenOrCancelProviderOwnedProgress(int elapsedMs)
  {
    ManualTimeProvider clock = new();
    using FakeBackgroundPollingChatClient fake = new(FakeOptions, clock);
    ChatResponse accepted = await fake.GetResponseAsync([new(ChatRole.User, "survives a cancelled check")],
      new() { AllowBackgroundResponses = true }, TestContext.Current.CancellationToken);
    ResponseContinuationToken token = Assert.IsAssignableFrom<ResponseContinuationToken>(accepted.ContinuationToken);
    clock.Advance(TimeSpan.FromMilliseconds(elapsedMs));
    using CancellationTokenSource cancellation = new();
    cancellation.Cancel();

    OperationCanceledException error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fake.GetResponseAsync(
      [], new() { ContinuationToken = token }, cancellation.Token));
    Assert.Equal(cancellation.Token, error.CancellationToken);
    if (elapsedMs == 0)
    {
      ChatResponse pending = await fake.GetResponseAsync([], new() { ContinuationToken = token }, TestContext.Current.CancellationToken);
      Assert.Same(token, pending.ContinuationToken);
      Assert.Empty(pending.Text);
      clock.Advance(TimeSpan.FromSeconds(6));
    }

    AssertFakeCompleted(await fake.GetResponseAsync([], new() { ContinuationToken = token }, TestContext.Current.CancellationToken),
      "survives a cancelled check");
  }

  [Theory]
  [InlineData(null)]
  [InlineData(false)]
  public async Task FakeBackground_RequiresExplicitBackgroundMode(bool? allowBackgroundResponses)
  {
    using FakeBackgroundPollingChatClient fake = new(FakeOptions, new ManualTimeProvider());
    ChatOptions? options = allowBackgroundResponses.HasValue ? new() { AllowBackgroundResponses = allowBackgroundResponses } : null;

    await Assert.ThrowsAsync<NotSupportedException>(() => fake.GetResponseAsync(
      [new(ChatRole.User, "unsupported synchronous response")], options, TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task FakeBackground_RejectsForeignContinuationTokensRatherThanStartingAnotherJob()
  {
    using FakeBackgroundPollingChatClient fake = new(FakeOptions, new ManualTimeProvider());

    await Assert.ThrowsAsync<InvalidOperationException>(() => fake.GetResponseAsync([], new()
    {
      AllowBackgroundResponses = true,
      ContinuationToken = new TestContinuationToken()
    }, TestContext.Current.CancellationToken));
  }

  [Fact]
  public void FakeBackground_PollingClientDoesNotSupportStreaming()
  {
    using FakeBackgroundPollingChatClient fake = new(FakeOptions, new ManualTimeProvider());

    Assert.Throws<NotSupportedException>(() => fake.GetStreamingResponseAsync(
      [new(ChatRole.User, "stream this job")],
      new() { AllowBackgroundResponses = true },
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task OpenApi_BackgroundRequiresExplicitMessageAndProviderWithoutAProviderDefault()
  {
    using RecordingChatClient fake = new();
    using RecordingChatClient openAi = new();
    await using BackgroundFactory factory = new(fake, openAi);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
    JsonElement document = await ReadJsonAsync(response, HttpStatusCode.OK);
    JsonElement paths = document.GetProperty("paths");
    JsonElement submit = paths.GetProperty("/background").GetProperty("post");
    JsonElement[] parameters = [.. submit.GetProperty("parameters").EnumerateArray()];

    Assert.Equal(new[] { "message", "provider" }, parameters.Select(parameter => parameter.GetProperty("name").GetString())
      .OrderBy(name => name, StringComparer.Ordinal));
    Assert.All(parameters, parameter =>
    {
      Assert.Equal("query", parameter.GetProperty("in").GetString());
      Assert.True(parameter.GetProperty("required").GetBoolean());
      Assert.Equal("string", parameter.GetProperty("schema").GetProperty("type").GetString());
      Assert.False(parameter.GetProperty("schema").TryGetProperty("default", out _));
    });
    Assert.True(submit.GetProperty("responses").TryGetProperty("202", out _));
    Assert.True(submit.GetProperty("responses").GetProperty("400").GetProperty("content")
      .TryGetProperty("application/problem+json", out _));
    Assert.True(submit.GetProperty("responses").GetProperty("503").GetProperty("content")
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
    AssertNoProviderWork(factory, fake, openAi);
  }

  [Fact]
  public async Task Registration_ConstructsKeyedFakeAndOpenAiResponsesClientsWithoutSendingProviderRequests()
  {
    await using BackgroundFactory factory = new();
    Assert.Null(factory.Services.GetService<IChatClient>());
    Assert.IsType<FakeBackgroundPollingChatClient>(factory.Services.GetRequiredKeyedService<IChatClient>("FAKE"));
    IChatClient openAi = factory.Services.GetRequiredKeyedService<IChatClient>("OPENAI");

#pragma warning disable OPENAI001 // Verify the Responses API registration without making a paid call.
    Assert.IsAssignableFrom<OpenAI.Responses.ResponsesClient>(openAi.GetService(typeof(OpenAI.Responses.ResponsesClient)));
#pragma warning restore OPENAI001
    ChatClientMetadata metadata = Assert.IsType<ChatClientMetadata>(openAi.GetService(typeof(ChatClientMetadata)));
    Assert.Equal("openai", metadata.ProviderName, ignoreCase: true);
    Assert.Equal(BackgroundFactory.ModelId, metadata.DefaultModelId);
  }

  [Fact]
  public async Task ShippedSettings_KeepSerilogButNoCredentialsOrProviderDefaults()
  {
    await using BackgroundFactory factory = new();
    string contentRoot = factory.Services.GetRequiredService<IWebHostEnvironment>().ContentRootPath;
    string settingsPath = Path.Combine(contentRoot, "appsettings.json");
    using JsonDocument settings = JsonDocument.Parse(await File.ReadAllTextAsync(settingsPath, TestContext.Current.CancellationToken));

    Assert.Equal(new[] { "FakeChatClientOptions", "Serilog" }, PropertyNames(settings.RootElement));
    JsonElement fakeOptions = settings.RootElement.GetProperty("FakeChatClientOptions");
    Assert.Equal(6000, fakeOptions.GetProperty("CompletionDelayMs").GetInt32());
    Assert.False(fakeOptions.TryGetProperty("StreamingChunkSize", out _));
    Assert.Equal("Information", settings.RootElement.GetProperty("Serilog").GetProperty("MinimumLevel").GetProperty("Default").GetString());
    Assert.Contains(settings.RootElement.GetProperty("Serilog").GetProperty("WriteTo").EnumerateArray(),
      sink => sink.GetProperty("Name").GetString() == "Console");
  }

  private static async Task<Uri> SubmitAsync(HttpClient client, string provider, string message)
  {
    using HttpResponseMessage response = await client.PostAsync(
      $"/background?message={Uri.EscapeDataString(message)}&provider={Uri.EscapeDataString(provider)}",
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

  private static void AssertNoProviderWork(BackgroundFactory factory, RecordingChatClient fake, RecordingChatClient openAi)
  {
    Assert.Equal(0, factory.FakeResolutions);
    Assert.Equal(0, factory.OpenAiResolutions);
    Assert.Empty(fake.Requests);
    Assert.Empty(openAi.Requests);
  }

  private static void AssertFakeCompleted(ChatResponse response, string prompt)
  {
    Assert.Null(response.ContinuationToken);
    ChatMessage message = Assert.Single(response.Messages);
    Assert.Equal(ChatRole.Assistant, message.Role);
    Assert.StartsWith($"Fake background response completed.\n\nYour prompt: {prompt}\n\n", message.Text);
    Assert.Contains("without holding the original HTTP request open.", message.Text);
  }

  private static IEnumerable<string> PropertyNames(JsonElement value) =>
    value.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal);

  private static ChatResponse Pending(ResponseContinuationToken token, string? text = null) =>
    text is null ? new() { ContinuationToken = token } : new(new ChatMessage(ChatRole.Assistant, text)) { ContinuationToken = token };

  private static ChatResponse Completed(string text) => new(new ChatMessage(ChatRole.Assistant, text));

  private static Func<ChatCall, Task<ChatResponse>> Return(ChatResponse response) => _ => Task.FromResult(response);

  private sealed class TestContinuationToken : ResponseContinuationToken;

  private sealed class ManualTimeProvider : TimeProvider
  {
    private DateTimeOffset utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => utcNow;

    public void Advance(TimeSpan elapsed) => utcNow += elapsed;
  }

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
    IChatClient? fakeClient = null,
    IChatClient? openAiClient = null,
    string? apiKey = BackgroundFactory.DummyApiKey,
    string? modelId = BackgroundFactory.ModelId,
    ServiceLifetime clientLifetime = ServiceLifetime.Singleton,
    int fakeCompletionDelayMs = 6000,
    bool development = false) : WebApplicationFactory<BackgroundResponsePolling.Program>
  {
    public const string DummyApiKey = "offline-dummy-key-not-a-real-credential";
    public const string ModelId = "offline-background-test-model";
    public int FakeResolutions { get; private set; }
    public int OpenAiResolutions { get; private set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment(development ? "Development" : "Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.Sources.Clear();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["FakeChatClientOptions:CompletionDelayMs"] = fakeCompletionDelayMs.ToString(System.Globalization.CultureInfo.InvariantCulture),
          ["OpenAI:ApiKey"] = apiKey,
          ["OpenAI:ModelId"] = modelId
        });
      });
      builder.ConfigureTestServices(services =>
      {
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = development);
        if (fakeClient is not null)
        {
          services.RemoveAllKeyed<IChatClient>("FAKE");
          services.AddKeyedChatClient("FAKE", _ =>
          {
            FakeResolutions++;
            return fakeClient;
          }, clientLifetime);
        }
        if (openAiClient is not null)
        {
          services.RemoveAllKeyed<IChatClient>("OPENAI");
          services.AddKeyedChatClient("OPENAI", _ =>
          {
            OpenAiResolutions++;
            return openAiClient;
          }, clientLifetime);
        }
      });
    }
  }
}
