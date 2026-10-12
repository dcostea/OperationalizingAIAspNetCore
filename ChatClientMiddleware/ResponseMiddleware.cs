using Microsoft.Extensions.AI;
using Serilog;
using System.Text.RegularExpressions;

namespace ChatClientMiddleware;

public static partial class ResponseMiddleware
{
  public static async Task<ChatResponse> SanitizeOutputAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);
    string sanitized = EmailAddress().Replace(response.Text, "[MASKED-EMAIL]");
    if (sanitized != response.Text)
    {
      Log.Warning("[MIDDLEWARE: RESPONSE] Email address masked in provider output");
      response.Messages.Last(message => message.Role == ChatRole.Assistant).Contents = [new TextContent(sanitized)];
    }

    return response;
  }

  [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b")]
  private static partial Regex EmailAddress();
}
