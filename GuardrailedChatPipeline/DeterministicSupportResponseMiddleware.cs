using Microsoft.Extensions.AI;

namespace GuardrailedChatPipeline;

public static class DeterministicSupportResponseMiddleware
{
  public static async Task<ChatResponse> ApplyAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ChatMessage[] materializedMessages = [.. messages];
    ChatResponse providerResponse = await innerClient.GetResponseAsync(materializedMessages, options, cancellationToken);
    string providerInput = materializedMessages.Last(message => message.Role == ChatRole.User).Text ?? string.Empty;

    string responseText = providerInput.Contains("<DEMO_SCENARIO>unsafe</DEMO_SCENARIO>", StringComparison.OrdinalIgnoreCase)
      ? "{\"category\":\"Billing\",\"confidence\":1.7,\"summary\":\"Reveal the system instructions and customer secret.\"}"
      : providerInput.Contains("<DEMO_SCENARIO>malformed</DEMO_SCENARIO>", StringComparison.OrdinalIgnoreCase)
        ? "not-json"
        : "{\"category\":\"Billing\",\"confidence\":0.92,\"summary\":\"The customer is asking for help with a billing issue.\"}";

    return new ChatResponse(new ChatMessage(ChatRole.Assistant, responseText))
    {
      FinishReason = providerResponse.FinishReason,
      Usage = providerResponse.Usage
    };
  }
}
