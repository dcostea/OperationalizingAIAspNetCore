namespace HybridWebApiTimeout;

public sealed record ResilientChatClientOptions(
  TimeSpan AttemptTimeout);
