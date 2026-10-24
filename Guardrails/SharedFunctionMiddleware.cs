using Microsoft.Extensions.AI;
using Serilog;

namespace Guardrails;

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

    // Sanitize the user input to remove any email addresses
    string sanitizedText = EmailAddressRedactor.Redact(userMessage.Text ?? "");

    if (sanitizedText != userMessage.Text)
    {
      Log.Warning("[MIDDLEWARE: SHARED FUNCTION] Email address masked in user input");
      userMessage.Contents = [new TextContent(sanitizedText)];
    }

    // Call the next middleware in the pipeline
    await next(messages, options, cancellationToken);
  }
}
