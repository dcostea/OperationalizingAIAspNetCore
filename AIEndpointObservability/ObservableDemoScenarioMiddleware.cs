using FakeChatClientTool;
using Microsoft.Extensions.AI;

namespace AIEndpointObservability;

public static class ObservableDemoScenarioMiddleware
{
  public static async Task<ChatResponse> ApplyAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ChatMessage[] materializedMessages = [.. messages];
    string prompt = materializedMessages.LastOrDefault(message => message.Role == ChatRole.User)?.Text ?? string.Empty;

    if (prompt.StartsWith("[DEMO:error]", StringComparison.Ordinal))
    {
      throw new FakeClientResultException("The provider is unavailable for this observability demonstration.", 503);
    }

    if (prompt.StartsWith("[DEMO:fallback]", StringComparison.Ordinal))
    {
      return new ChatResponse(new ChatMessage(
        ChatRole.Assistant,
        "[FALLBACK: TIER 2] Secondary provider response. [DOWNGRADED MODEL] 'A local fallback answered the request.'"))
      {
        FinishReason = ChatFinishReason.Stop,
        Usage = new UsageDetails
        {
          InputTokenCount = 12,
          OutputTokenCount = 9,
          TotalTokenCount = 21
        }
      };
    }

    return await innerClient.GetResponseAsync(materializedMessages, options, cancellationToken);
  }
}
