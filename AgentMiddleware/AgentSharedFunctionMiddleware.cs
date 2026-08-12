using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace AgentMiddleware;

internal static class AgentSharedFunctionMiddleware
{
  public static async Task AuthorizeAndEnrichAsync(
    IEnumerable<ChatMessage> messages,
    AgentSession? session,
    AgentRunOptions? options,
    Func<IEnumerable<ChatMessage>, AgentSession?, AgentRunOptions?, CancellationToken, Task> next,
    CancellationToken cancellationToken)
  {
    string? operatorRole = null;
    string? mission = null;
    session?.StateBag.TryGetValue("operator", out operatorRole);
    session?.StateBag.TryGetValue("mission", out mission);

    if (!string.Equals(operatorRole, "driver", StringComparison.OrdinalIgnoreCase))
    {
      throw new UnauthorizedAccessException("Only an operator with the driver role can run movement tools.");
    }

    ChatMessage[] enrichedMessages = [.. messages];
    if (mission is not null && enrichedMessages.Length > 0)
    {
      ChatMessage latest = enrichedMessages[^1];
      enrichedMessages[^1] = new ChatMessage(latest.Role, $"[{mission}] {latest.Text}");
    }

    await next(enrichedMessages, session, options, cancellationToken);
  }
}
