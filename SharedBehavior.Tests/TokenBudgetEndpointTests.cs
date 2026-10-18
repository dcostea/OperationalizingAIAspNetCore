using FakeChatClientTool;
using CostControlMiddleware;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class TokenBudgetEndpointTests
{
  [Fact]
  public async Task BudgetLogs_ShowReservationAndBothRejectionReasons()
  {
    RecordingLogger logger = new();
    using FakeChatClient provider = new(new FakeChatClientOptions(LatencyMs: 0));
    using IChatClient chatClient = provider.AsBuilder()
      .UseTokenBudget(10, TimeSpan.FromHours(1), 5, logger)
      .Build();

    await chatClient.GetResponseAsync([new(ChatRole.User, "12345678901234567890")],
      cancellationToken: TestContext.Current.CancellationToken);
    await Assert.ThrowsAsync<TokenBudgetRejectedException>(() => chatClient.GetResponseAsync(
      [new(ChatRole.User, "1234")], cancellationToken: TestContext.Current.CancellationToken));
    await Assert.ThrowsAsync<TokenBudgetRejectedException>(() => chatClient.GetResponseAsync(
      [new(ChatRole.User, new string('a', 24))], cancellationToken: TestContext.Current.CancellationToken));

    Assert.Collection(logger.Messages,
      entry => Assert.Equal("[TOKEN BUDGET] ADMITTED — estimate 10 (5 input + 5 output); remaining 0/10; window 3600s", entry),
      entry => Assert.Equal("[TOKEN BUDGET] REJECTED — estimate 6, remaining 0/10; provider skipped", entry),
      entry => Assert.Equal("[TOKEN BUDGET] REJECTED — estimate 11 > window budget 10; provider skipped", entry));
    Assert.Equal(1, provider.GetStats().TotalCalls);
  }

  private sealed class RecordingLogger : ILogger
  {
    public List<string> Messages { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
      Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
  }

}
