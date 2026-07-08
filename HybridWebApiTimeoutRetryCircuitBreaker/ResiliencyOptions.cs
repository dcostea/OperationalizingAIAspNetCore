namespace HybridWebApiTimeoutRetryCircuitBreaker;

public sealed record ResiliencyOptions(
  TimeSpan AttemptTimeout,
  int MaxRetryAttempts,
  TimeSpan RetryBaseDelay,
  double FailureRatio,
  TimeSpan SamplingDuration,
  int MinimumThroughput,
  TimeSpan BreakDuration);
