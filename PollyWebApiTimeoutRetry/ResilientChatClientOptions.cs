namespace WebApiTimeoutRetry;

public sealed class ResilientChatClientOptions
{
  public int MaxRetryAttempts { get; set; } = 2;
  public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(200);
  public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(2);
}
