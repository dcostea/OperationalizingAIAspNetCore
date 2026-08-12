using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace AgentMiddleware;

internal static class AgentResponseMiddleware
{
  public static async Task<AgentResponse> AddAuditEnvelopeAsync(
    IEnumerable<ChatMessage> messages,
    AgentSession? session,
    AgentRunOptions? options,
    AIAgent innerAgent,
    CancellationToken cancellationToken)
  {
    AgentResponse response = await innerAgent.RunAsync(
      messages,
      session,
      options,
      cancellationToken);

    string? mission = null;
    session?.StateBag.TryGetValue("mission", out mission);
    string prefix = $"[{DateTimeOffset.UtcNow:o}] [agent:{innerAgent.Name}] [mission:{mission ?? "none"}] ";

    foreach (ChatMessage message in response.Messages)
    {
      if (message.Role == ChatRole.Assistant && message.Text is not null)
      {
        message.Contents = [new TextContent($"{prefix}{message.Text}")];
      }
    }

    return response;
  }
}
