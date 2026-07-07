namespace WebApiTimeout;

public sealed record ResilientChatClientOptions(
  TimeSpan AttemptTimeout);
