using Microsoft.Extensions.AI;

namespace ProviderFallback;

public sealed class FallbackChatOptions : ChatOptions
{
  public FallbackScenario Scenario { get; init; }
}
