namespace HybridWebApiTimeoutRetry;

public sealed record ResiliencyOptions(
  TimeSpan AttemptTimeout,
  int MaxRetryAttempts,
  TimeSpan RetryBaseDelay);
