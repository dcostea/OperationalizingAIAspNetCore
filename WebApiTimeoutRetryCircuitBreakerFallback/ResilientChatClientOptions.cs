namespace WebApiTimeoutRetryCircuitBreakerFallback;

public sealed record ResilientChatClientOptions(
  TimeSpan AttemptTimeout,
  int MaxRetryAttempts,
  TimeSpan RetryBaseDelay,
  int FailureThreshold,
  TimeSpan BreakDuration,
  string DegradedMessage);