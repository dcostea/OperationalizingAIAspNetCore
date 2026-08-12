using Microsoft.Extensions.AI;
using System.Text.RegularExpressions;

namespace ChatClientMiddleware;

internal static partial class ChatClientSharedFunctionMiddleware
{
  public static async Task RedactEmailAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    Func<IEnumerable<ChatMessage>, ChatOptions?, CancellationToken, Task> next,
    CancellationToken cancellationToken)
  {
    ChatMessage[] sanitizedMessages = [.. messages.Select(message =>
      message.Role == ChatRole.User && message.Text is not null
        ? new ChatMessage(message.Role, EmailAddress().Replace(message.Text, "[REDACTED-EMAIL]"))
        : message)];

    await next(sanitizedMessages, options, cancellationToken);
  }

  [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b")]
  private static partial Regex EmailAddress();
}
