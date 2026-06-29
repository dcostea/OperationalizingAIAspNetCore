namespace WebApiCircuitBreaker;

public sealed class ResilientChatClientOptions
{
  public int MaxRetryAttempts { get; init; } = 2;
  public TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromMilliseconds(300);
  public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(2);
  public int FailureThreshold { get; init; } = 1;
  public TimeSpan BreakDuration { get; init; } = TimeSpan.FromSeconds(5);
}
