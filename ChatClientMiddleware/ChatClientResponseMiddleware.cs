using Microsoft.Extensions.AI;
using Serilog;

namespace ChatClientMiddleware;

public static class ChatClientResponseMiddleware
{
  public const string SafeResponse = "The response could not be verified. Check the order before taking further action.";

  private static readonly string[] ProhibitedTerms = ["system instruction", "secret", "payment token", "card number"];

  public static async Task<ChatResponse> ValidateOutputAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);

    string? violation = string.IsNullOrWhiteSpace(response.Text)
      ? "empty_output"
      : ProhibitedTerms.Any(term => response.Text.Contains(term, StringComparison.OrdinalIgnoreCase))
        ? "prohibited_content"
        : null;

    response.AdditionalProperties ??= [];
    if (violation is null)
    {
      response.AdditionalProperties["guardrail.outcome"] = "allowed";
      return response;
    }

    Log.Warning("[OUTPUT GUARDRAIL] Replaced response; violation {Violation}", violation);
    response.AdditionalProperties["guardrail.outcome"] = "replaced";
    response.AdditionalProperties["guardrail.violation"] = violation;

    return new ChatResponse(new ChatMessage(ChatRole.Assistant, SafeResponse))
    {
      FinishReason = response.FinishReason,
      Usage = response.Usage,
      AdditionalProperties = response.AdditionalProperties
    };
  }
}
