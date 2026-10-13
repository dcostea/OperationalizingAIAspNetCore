using FakeChatClientTool;
using Microsoft.Extensions.AI;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class FakeChatClientTests
{
  [Fact]
  public async Task StreamingResponse_ConcatenatedTextMatchesNonStreamingResponse()
  {
    FakeChatClient client = new(new FakeChatClientOptions(StreamingChunkDelayMs: 0));
    ChatMessage[] messages = [new(ChatRole.User, "stream this deterministic response")];

    ChatResponse response = await client.GetResponseAsync(messages, cancellationToken: TestContext.Current.CancellationToken);
    List<ChatResponseUpdate> updates = [];
    await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages, cancellationToken: TestContext.Current.CancellationToken))
    {
      updates.Add(update);
    }

    Assert.Equal(response.Text, string.Concat(updates.Select(update => update.Text)));
    Assert.Equal(response.FinishReason, updates[^1].FinishReason);
  }

  [Fact]
  public async Task StreamingResponse_CancellationCountsCallWithoutMarkingSuccessOrFailure()
  {
    FakeChatClient client = new(new FakeChatClientOptions(LatencyMs: 30));
    using CancellationTokenSource cancellation = new();
    cancellation.CancelAfter(TimeSpan.FromMilliseconds(1));

    await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
    {
      await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(
        [new(ChatRole.User, "cancel me")],
        cancellationToken: cancellation.Token))
      {
      }
    });

    FakeChatClientStats stats = client.GetStats();
    Assert.Equal(1, stats.TotalCalls);
    Assert.Equal(0, stats.SuccessfulCalls);
    Assert.Equal(0, stats.FailedCalls);
    Assert.Equal(0, stats.EstimatedInputTokenCount);
    Assert.Equal(0, stats.EstimatedOutputTokenCount);
  }

  [Fact]
  public async Task Response_ContainsOnlyAnswerContent()
  {
    FakeChatClient client = new(new FakeChatClientOptions());

    ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "hello")], cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal("hello", response.Text);
  }

  [Fact]
  public async Task ProviderFailure_PreservesNumericStatusWithoutDuplicatingStatusInMessage()
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      Scenario: FakeChatClientScenario.RandomServerError,
      Randomness: 1));

    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")], cancellationToken: TestContext.Current.CancellationToken));

    Assert.Equal(500, exception.Status);
    Assert.Null(exception.ErrorCode);
    Assert.False(exception.Data.Contains(FakeClientResultException.ErrorCodeDataKey));
    Assert.DoesNotContain("500 Internal Server Error", exception.Message);
  }

  [Fact]
  public async Task RequestRateLimited_AllowsConfiguredWindowBudgetThenRejects()
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      Scenario: FakeChatClientScenario.RequestRateLimited,
      RequestPermitLimit: 1,
      RequestWindow: TimeSpan.FromMinutes(1)));

    await client.GetResponseAsync([new(ChatRole.User, "hello")], cancellationToken: TestContext.Current.CancellationToken);
    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")], cancellationToken: TestContext.Current.CancellationToken));

    Assert.Equal(429, exception.Status);
    Assert.Null(exception.ErrorCode);
    Assert.False(exception.Data.Contains(FakeClientResultException.ErrorCodeDataKey));
    Assert.DoesNotContain("429 Too Many Requests", exception.Message);
    Assert.Contains("Limit: 1 requests per 00:01:00 window", exception.Message);

    FakeChatClientStats stats = client.GetStats();
    Assert.Equal(2, stats.TotalCalls);
    Assert.Equal(1, stats.SuccessfulCalls);
    Assert.Equal(1, stats.FailedCalls);
    Assert.Equal(2, stats.CallsInCurrentRequestWindow);
    Assert.Equal(1, stats.EstimatedInputTokenCount);
    Assert.Equal(1, stats.EstimatedOutputTokenCount);
  }

  [Fact]
  public async Task RequestRateLimited_WindowStartsWithFirstRequest()
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      Scenario: FakeChatClientScenario.RequestRateLimited,
      RequestPermitLimit: 1,
      RequestWindow: TimeSpan.FromSeconds(1)));

    await Task.Delay(TimeSpan.FromMilliseconds(750), cancellationToken: TestContext.Current.CancellationToken);
    await client.GetResponseAsync([new(ChatRole.User, "hello")], cancellationToken: TestContext.Current.CancellationToken);
    await Task.Delay(TimeSpan.FromMilliseconds(400), cancellationToken: TestContext.Current.CancellationToken);

    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")], cancellationToken: TestContext.Current.CancellationToken));

    Assert.Equal(429, exception.Status);
  }

  [Fact]
  public async Task TokenRateLimited_DoesNotChargeRejectedRequestToTokenWindow()
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      Scenario: FakeChatClientScenario.TokenRateLimited,
      TokenLimit: 4,
      TokenEvaluationWindow: TimeSpan.FromMinutes(1)));

    await client.GetResponseAsync([new(ChatRole.User, "12345678")], cancellationToken: TestContext.Current.CancellationToken);
    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "12345678")], cancellationToken: TestContext.Current.CancellationToken));

    Assert.Equal(429, exception.Status);
    Assert.Null(exception.ErrorCode);
    Assert.False(exception.Data.Contains(FakeClientResultException.ErrorCodeDataKey));

    FakeChatClientStats stats = client.GetStats();
    Assert.Equal(2, stats.TotalCalls);
    Assert.Equal(1, stats.SuccessfulCalls);
    Assert.Equal(1, stats.FailedCalls);
    Assert.Equal(4, stats.EstimatedTokensInCurrentWindow);
    Assert.Equal(2, stats.EstimatedInputTokenCount);
    Assert.Equal(2, stats.EstimatedOutputTokenCount);
  }

  [Fact]
  public async Task TokenRateLimited_WindowStartsWithFirstRequest()
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      Scenario: FakeChatClientScenario.TokenRateLimited,
      TokenLimit: 2,
      TokenEvaluationWindow: TimeSpan.FromSeconds(1)));

    await Task.Delay(TimeSpan.FromMilliseconds(750), cancellationToken: TestContext.Current.CancellationToken);
    await client.GetResponseAsync([new(ChatRole.User, "1234")], cancellationToken: TestContext.Current.CancellationToken);
    await Task.Delay(TimeSpan.FromMilliseconds(400), cancellationToken: TestContext.Current.CancellationToken);

    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "1234")], cancellationToken: TestContext.Current.CancellationToken));

    Assert.Equal(429, exception.Status);
  }

  [Fact]
  public async Task InsufficientQuota_ExposesOpenAiErrorPayloadCode()
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      Scenario: FakeChatClientScenario.InsufficientQuota));

    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")], cancellationToken: TestContext.Current.CancellationToken));

    Assert.Equal(429, exception.Status);
    Assert.Equal("insufficient_quota", exception.ErrorCode);
    Assert.Equal("insufficient_quota", exception.Data[FakeClientResultException.ErrorCodeDataKey]);
  }

  [Fact]
  public async Task ServiceUnavailable_DoesNotInventOpenAiErrorPayloadCode()
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      Scenario: FakeChatClientScenario.ServiceUnavailable));

    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")], cancellationToken: TestContext.Current.CancellationToken));

    Assert.Equal(503, exception.Status);
    Assert.Null(exception.ErrorCode);
    Assert.False(exception.Data.Contains(FakeClientResultException.ErrorCodeDataKey));
  }

  public static TheoryData<string, ChatFinishReason, string> TruncationCases => new()
  {
    { "longer than five", ChatFinishReason.Length, "longe" },
    { "short", ChatFinishReason.Stop, "short" }
  };

  [Theory]
  [MemberData(nameof(TruncationCases))]
  public async Task TruncatedResponse_ReportsWhetherOutputWasActuallyTruncated(
    string prompt,
    ChatFinishReason expectedFinishReason,
    string expectedText)
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      Scenario: FakeChatClientScenario.TruncatedResponse,
      TruncatedResponseCharacterLimit: 5));

    ChatResponse response = await client.GetResponseAsync(
      [new(ChatRole.User, prompt)], cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal(expectedFinishReason, response.FinishReason);
    Assert.Equal(expectedText, response.Text);
  }

  [Fact]
  public async Task ContentFilteredResponse_IsSuccessfulWithEmptyContent()
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      Scenario: FakeChatClientScenario.ContentFilteredResponse));

    ChatResponse response = await client.GetResponseAsync(
      [new(ChatRole.User, "filtered prompt")], cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal(ChatFinishReason.ContentFilter, response.FinishReason);
    Assert.Empty(response.Text);
    Assert.Equal(0, response.Usage?.OutputTokenCount);
  }
}
