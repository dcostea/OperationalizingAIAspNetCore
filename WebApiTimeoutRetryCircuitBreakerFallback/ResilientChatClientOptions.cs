namespace WebApiRetryCircuitBreakerFallback;

public sealed record ResilientChatClientOptions
{
  public int MaxRetryAttempts { get; init; }
  public TimeSpan RetryBaseDelay { get; init; }
  public TimeSpan AttemptTimeout { get; init; }
  public int FailureThreshold { get; init; }
  public TimeSpan BreakDuration { get; init; }
  public TimeSpan CacheTtl { get; init; } = TimeSpan.FromSeconds(30);
}
