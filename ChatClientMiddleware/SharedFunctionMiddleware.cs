using Microsoft.Extensions.AI;
using Serilog;

namespace ChatClientMiddleware;

public static class SharedFunctionMiddleware
{
  public static async Task SanitizeInputAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    Func<IEnumerable<ChatMessage>, ChatOptions?, CancellationToken, Task> next,
    CancellationToken cancellationToken)
  {
    cancellationToken.ThrowIfCancellationRequested();
    ChatMessage userMessage = messages.Last(message => message.Role == ChatRole.User);
    string sanitizedText = EmailAddressRedactor.Redact(userMessage.Text ?? "");

    if (sanitizedText != userMessage.Text)
    {
      Log.Information("[MIDDLEWARE: SHARED FUNCTION] Email address masked in user input");
      userMessage.Contents = [new TextContent(sanitizedText)];
    }

    await next(messages, options, cancellationToken);
  }
}
