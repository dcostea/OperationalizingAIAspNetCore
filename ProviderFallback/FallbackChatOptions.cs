using Microsoft.Extensions.AI;

namespace ProviderFallback;

public sealed class FallbackChatOptions : ChatOptions
{
  public FallbackStage Scenario { get; init; }
}
