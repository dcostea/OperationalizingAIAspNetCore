using Microsoft.Extensions.AI;
using Serilog;

namespace ChatClientMiddleware;

public static class FunctionCallingMiddleware
{
  public const string ApprovalRequiredMessage = "Approve the announcement before publishing.";

  public static async ValueTask<object?> EnforceApprovalAsync(
    FunctionInvocationContext context,
    CancellationToken cancellationToken)
  {
    string name = context.Function.Name;
    if (name == nameof(AnnouncementTools.Publish) && !HasApproval(context))
    {
      Log.Warning("[MIDDLEWARE: FUNCTION CALLING] Tool call \"Publish\" denied: prior \"Approve\" not found");
      throw new InvalidOperationException(ApprovalRequiredMessage);
    }

    if (name == nameof(AnnouncementTools.Publish))
    {
      Log.Information("[MIDDLEWARE: FUNCTION CALLING] Tool call \"Publish\" allowed: prior \"Approve\" found");
    }

    object? result = await context.Function.InvokeAsync(context.Arguments, cancellationToken);
    Log.Information("[TOOL RESPONSE] \"{Tool}\": \"{Result}\"", name, result);
    return result;
  }

  private static bool HasApproval(FunctionInvocationContext context) =>
    context.Messages.Any(message => message.Role == ChatRole.Assistant
      && message.Contents.OfType<FunctionCallContent>()
        .Any(call => call.Name == nameof(AnnouncementTools.Approve)));
}
