namespace WebApiTimeoutRetry;

public sealed record ResilientChatClientOptions(
  TimeSpan AttemptTimeout,
  int MaxRetryAttempts,
  TimeSpan RetryBaseDelay);
