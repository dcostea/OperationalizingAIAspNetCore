using Microsoft.Extensions.AI;
using Serilog;

namespace ChatClientMiddleware;

public static class ChatClientFunctionCallingMiddleware
{
  public static async ValueTask<object?> ConstrainAndAuditAsync(
    FunctionInvocationContext context,
    CancellationToken cancellationToken)
  {
    cancellationToken.ThrowIfCancellationRequested();
    string name = context.Function.Name;
    if (name is not (nameof(AnnouncementTools.Preview) or nameof(AnnouncementTools.Publish)))
    {
      Log.Warning("[TOOL] DENIED — unknown function {Function}", name);
      throw new InvalidOperationException("The requested function is not permitted.");
    }

    // Gate the side-effecting tool on a successful earlier Preview of the exact same text.
    if (name == nameof(AnnouncementTools.Publish) && !HasSuccessfulPreview(context))
    {
      Log.Warning("[TOOL] DENIED — Publish requires a successful Preview of the same text");
      throw new InvalidOperationException("Preview the same announcement text before publishing.");
    }

    Log.Information("[TOOL] ALLOWED — {Function}", name);
    object? result = await context.Function.InvokeAsync(context.Arguments, cancellationToken);
    Log.Information("[TOOL] EXECUTED — {Function}", name);
    return result;
  }

  private static bool HasSuccessfulPreview(FunctionInvocationContext context)
  {
    string? text = context.Arguments.TryGetValue("text", out object? value) ? value?.ToString() : null;
    if (string.IsNullOrWhiteSpace(text)) return false;

    // Match both call/result IDs and text in invocation history; prompt instructions alone are not authorization.
    HashSet<string> previewCallIds = [];
    foreach (ChatMessage message in context.Messages)
    {
      if (message.Role == ChatRole.Assistant)
      {
        foreach (FunctionCallContent call in message.Contents.OfType<FunctionCallContent>())
        {
          if (call.CallId == context.CallContent.CallId) return false;

          if (call.Name == nameof(AnnouncementTools.Preview)
            && call.Arguments?.TryGetValue("text", out object? previewText) == true
            && string.Equals(previewText?.ToString(), text, StringComparison.Ordinal))
          {
            previewCallIds.Add(call.CallId);
          }
        }
      }
      else if (message.Role == ChatRole.Tool && message.Contents.OfType<FunctionResultContent>()
        .Any(result => result.Exception is null && previewCallIds.Contains(result.CallId)))
      {
        return true;
      }
    }

    return false;
  }
}
