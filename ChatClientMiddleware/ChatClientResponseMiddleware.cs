using Microsoft.Extensions.AI;
using Serilog;

namespace ChatClientMiddleware;

public static class ChatClientResponseMiddleware
{
  public const string OutcomePropertyName = "output-validation.outcome";
  public const string ViolationPropertyName = "output-validation.violation";
  public const string SafeResponse = "No usable confirmation was returned. Check publication status before retrying.";

  public static async Task<ChatResponse> ValidateOutputAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);
    string? violation = string.IsNullOrWhiteSpace(response.Text) ? "empty_output"
      : response.Text.Contains("Internal diagnostics:", StringComparison.OrdinalIgnoreCase)
        ? "unsafe_output" : null;

    response.AdditionalProperties ??= [];
    response.AdditionalProperties[ViolationPropertyName] = violation;
    if (violation is not null)
    {
      // Replace unsafe or empty model text on the same response; this does not undo tool actions.
      Log.Warning("[OUTPUT] REPLACED — {Violation}", violation);
      response.AdditionalProperties[OutcomePropertyName] = "replaced";
      response.Messages.Last(message => message.Role == ChatRole.Assistant).Contents = [new TextContent(SafeResponse)];
      return response;
    }

    response.AdditionalProperties[OutcomePropertyName] = "allowed";
    Log.Information("[OUTPUT] ALLOWED");
    return response;
  }
}
