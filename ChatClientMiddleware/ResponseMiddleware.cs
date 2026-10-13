using Microsoft.Extensions.AI;
using Serilog;

namespace ChatClientMiddleware;

public static class ResponseMiddleware
{
  public static async Task<ChatResponse> SanitizeOutputAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);

    string sanitized = EmailAddressRedactor.Redact(response.Text);
    if (sanitized != response.Text)
    {
      Log.Warning("[MIDDLEWARE: RESPONSE] Email address masked in provider output");
      response.Messages.Last(message => message.Role == ChatRole.Assistant).Contents = [new TextContent(sanitized)];
    }

    return response;
  }
}
