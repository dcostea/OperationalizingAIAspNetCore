using Microsoft.Extensions.AI;
using Serilog;
using System.Text.RegularExpressions;

namespace ChatClientMiddleware;

public static partial class SharedFunctionMiddleware
{
  public static async Task SanitizeInputAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    Func<IEnumerable<ChatMessage>, ChatOptions?, CancellationToken, Task> next,
    CancellationToken cancellationToken)
  {
    bool masked = false;
    IEnumerable<ChatMessage> sanitized = messages.Select(message =>
    {
      if (message.Role != ChatRole.User) return message;

      string text = message.Text ?? "";
      string sanitizedText = EmailAddress().Replace(text, "[MASKED-EMAIL]");
      if (sanitizedText != text)
      {
        masked = true;
      }

      return new ChatMessage(ChatRole.User, sanitizedText);
    }).ToList();

    if (masked)
    {
      Log.Information("[MIDDLEWARE: SHARED FUNCTION] Email address masked in user input");
    }

    await next(sanitized, options, cancellationToken);
  }

  [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b")]
  private static partial Regex EmailAddress();
}
