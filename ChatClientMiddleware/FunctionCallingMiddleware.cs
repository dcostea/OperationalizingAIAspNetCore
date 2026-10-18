using Microsoft.Extensions.AI;
using Serilog;

namespace ChatClientMiddleware;

public static class FunctionCallingMiddleware
{
  private const string AllowedDomain = ".org";

  public static async ValueTask<object?> RestrictSendEmailAsync(
    FunctionInvocationContext context,
    CancellationToken cancellationToken)
  {
    string recipient = context.Arguments["recipient"]!.ToString()!;
    if (!recipient.EndsWith(AllowedDomain, StringComparison.OrdinalIgnoreCase))
    {
      Log.Warning($"[MIDDLEWARE: FUNCTION CALLING] SendEmail blocked because the recipient is not in a {AllowedDomain} domain");
      return $"Email not sent: the recipient must use a {AllowedDomain} domain.";
    }

    Log.Information($"[MIDDLEWARE: FUNCTION CALLING] SendEmail allowed for a {AllowedDomain} recipient domain");
    return await context.Function.InvokeAsync(context.Arguments, cancellationToken);
  }
}
