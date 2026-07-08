namespace WebApiTimeoutRetryCircuitBreakerFallback;

public sealed record ResilientChatClientOptions
{
  public int MaxRetryAttempts { get; init; }
  public TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromMilliseconds(200);
  public TimeSpan AttemptTimeout { get; init; }
  public double FailureRatio { get; init; } = 0.5;
  public TimeSpan SamplingDuration { get; init; } = TimeSpan.FromSeconds(10);
  public int MinimumThroughput { get; init; } = 4;
  public TimeSpan BreakDuration { get; init; } = TimeSpan.FromSeconds(15);

  /// <summary>
  /// Maximum number of distinct prompts to keep in the in-memory response cache.
  /// When the limit is reached the oldest entry is evicted before inserting a new one.
  /// In production, prefer IMemoryCache with a TTL and size limit.
  /// </summary>
  public int ResponseCacheCapacity { get; init; } = 50;
}
