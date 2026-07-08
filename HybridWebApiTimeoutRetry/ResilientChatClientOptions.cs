namespace HybridWebApiTimeoutRetry;

public sealed record ResilientChatClientOptions(
  TimeSpan AttemptTimeout,
  int MaxRetryAttempts,
  TimeSpan RetryBaseDelay);
