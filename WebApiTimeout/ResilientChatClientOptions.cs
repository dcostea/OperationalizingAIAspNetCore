namespace WebApiTimeout;

public sealed class ResilientChatClientOptions
{
  public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(2);
  public string FallbackAnswer { get; set; } = "The AI provider is taking too long. Please try again later.";
}
