namespace FakeChatClientKit;

public sealed class FakeChatClientStats
{
  public int TotalCalls { get; init; }

  public int SuccessfulCalls { get; init; }

  public int RequestRateLimitedCalls { get; init; }

  public int TokenRateLimitedCalls { get; init; }

  public int TransientServerErrorCalls { get; init; }

  public int NonTransientErrorCalls { get; init; }

  public int RequestsInCurrentWindow { get; init; }

  public int EstimatedTokensInCurrentWindow { get; init; }

  public int EstimatedPromptTokens { get; init; }

  public int EstimatedCompletionTokens { get; init; }

  public int InFlight { get; init; }

  public int MaxObservedConcurrency { get; init; }
}
