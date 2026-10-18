using CostControlMiddleware;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class CostControlMiddlewareTests
{
  [Fact]
  public async Task TokenBudget_OversizedRequestDoesNotInvokeProvider()
  {
    FakeChatClient provider = new(new FakeChatClientOptions());
    IChatClient client = provider.AsBuilder()
      .UseTokenBudget(tokensPerWindow: 4, window: TimeSpan.FromMinutes(1), estimatedOutputTokens: 2)
      .Build();

    await Assert.ThrowsAsync<TokenBudgetRejectedException>(
      () => client.GetResponseAsync([new(ChatRole.User, "123456789012")], cancellationToken: TestContext.Current.CancellationToken));

    Assert.Equal(0, provider.GetStats().TotalCalls);
  }

  [Fact]
  public async Task TokenBudget_ExhaustedWindowDoesNotInvokeProviderAgain()
  {
    FakeChatClient provider = new(new FakeChatClientOptions());
    IChatClient client = provider.AsBuilder()
      .UseTokenBudget(tokensPerWindow: 4, window: TimeSpan.FromMinutes(1), estimatedOutputTokens: 2)
      .Build();

    await client.GetResponseAsync([new(ChatRole.User, "12345678")], cancellationToken: TestContext.Current.CancellationToken);
    await Assert.ThrowsAsync<TokenBudgetRejectedException>(
      () => client.GetResponseAsync([new(ChatRole.User, "12345678")], cancellationToken: TestContext.Current.CancellationToken));

    Assert.Equal(1, provider.GetStats().TotalCalls);
  }

}
