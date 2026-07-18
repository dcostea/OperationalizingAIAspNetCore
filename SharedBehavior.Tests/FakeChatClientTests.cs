using FakeChatClientKit;
using Microsoft.Extensions.AI;
using System.ClientModel;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class FakeChatClientTests
{
  [Fact]
  public async Task Response_ContainsOnlyAnswerContent()
  {
    FakeChatClient client = new(new FakeChatClientOptions(ProviderName: "Primary provider"));

    ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "hello")]);

    Assert.Equal("hello", response.Text);
  }

  [Fact]
  public async Task ProviderFailure_PreservesNumericStatusWithoutDuplicatingStatusInMessage()
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      ProviderName: "Primary provider",
      Scenario: FakeChatClientScenario.RandomServerError,
      Randomness: 1));

    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")]));

    Assert.Equal(500, exception.Status);
    Assert.Null(exception.ErrorCode);
    Assert.DoesNotContain("500 Internal Server Error", exception.Message);
  }

  [Fact]
  public async Task RequestRateLimited_AllowsConfiguredWindowBudgetThenRejects()
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      Scenario: FakeChatClientScenario.RequestRateLimited,
      RequestLimitPerMinute: 1,
      RequestEvaluationWindowSeconds: 60));

    await client.GetResponseAsync([new(ChatRole.User, "hello")]);
    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")]));

    Assert.Equal(429, exception.Status);
    Assert.Null(exception.ErrorCode);
    Assert.DoesNotContain("429 Too Many Requests", exception.Message);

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
      RequestLimitPerMinute: 1,
      RequestEvaluationWindowSeconds: 1));

    await Task.Delay(TimeSpan.FromMilliseconds(750));
    await client.GetResponseAsync([new(ChatRole.User, "hello")]);
    await Task.Delay(TimeSpan.FromMilliseconds(400));

    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")]));

    Assert.Equal(429, exception.Status);
  }

  [Fact]
  public async Task TokenRateLimited_DoesNotChargeRejectedRequestToTokenWindow()
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      Scenario: FakeChatClientScenario.TokenRateLimited,
      TokenLimit: 4,
      TokenEvaluationWindow: TimeSpan.FromMinutes(1)));

    await client.GetResponseAsync([new(ChatRole.User, "12345678")]);
    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "12345678")]));

    Assert.Equal(429, exception.Status);
    Assert.Null(exception.ErrorCode);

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

    await Task.Delay(TimeSpan.FromMilliseconds(750));
    await client.GetResponseAsync([new(ChatRole.User, "1234")]);
    await Task.Delay(TimeSpan.FromMilliseconds(400));

    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "1234")]));

    Assert.Equal(429, exception.Status);
  }

  [Theory]
  [InlineData(FakeChatClientScenario.InsufficientQuota, 429, "insufficient_quota")]
  [InlineData(FakeChatClientScenario.ServiceUnavailable, 503, null)]
  public async Task ApiErrorScenario_ExposesOpenAiErrorMetadata(
    FakeChatClientScenario scenario,
    int status,
    string? errorCode)
  {
    FakeChatClient client = new(new FakeChatClientOptions(Scenario: scenario));

    FakeClientResultException exception = await Assert.ThrowsAsync<FakeClientResultException>(
      () => client.GetResponseAsync([new(ChatRole.User, "hello")]));

    Assert.Equal(status, exception.Status);
    Assert.Equal(errorCode, exception.ErrorCode);
  }

  [Fact]
  public async Task TruncatedResponse_IsSuccessfulWithLengthFinishReason()
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      Scenario: FakeChatClientScenario.TruncatedResponse,
      TruncatedResponseCharacterLimit: 5));

    ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "hello")]);

    Assert.Equal(ChatFinishReason.Length, response.FinishReason);
    Assert.Equal(5, response.Text.Length);
  }

  [Fact]
  public async Task ContentFilteredResponse_IsSuccessfulWithEmptyContent()
  {
    FakeChatClient client = new(new FakeChatClientOptions(
      Scenario: FakeChatClientScenario.ContentFilteredResponse));

    ChatResponse response = await client.GetResponseAsync(
      [new(ChatRole.User, "filtered prompt")]);

    Assert.Equal(ChatFinishReason.ContentFilter, response.FinishReason);
    Assert.Empty(response.Text);
    Assert.Equal(0, response.Usage?.OutputTokenCount);
  }
}
