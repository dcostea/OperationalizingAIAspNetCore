namespace WebApiTimeout;

public sealed class ResilientChatClientOptions
{
  public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(2);
}
