using Microsoft.Extensions.AI;
using Serilog;

namespace ChatClientMiddleware;

public static class FunctionCallingMiddleware
{
  private const string AllowedDomainSuffix = ".org";

  public static async ValueTask<object?> RestrictSendEmailAsync(
    FunctionInvocationContext context,
    CancellationToken cancellationToken)
  {
    string recipient = context.Arguments["recipient"]!.ToString()!;
    if (!recipient.EndsWith(AllowedDomainSuffix, StringComparison.OrdinalIgnoreCase))
    {
      Log.Warning($"[MIDDLEWARE: FUNCTION CALLING] SendEmail blocked because the recipient is not in a {AllowedDomainSuffix} domain");
      return $"Email not sent: the recipient must use a {AllowedDomainSuffix} domain.";
    }

    Log.Information($"[MIDDLEWARE: FUNCTION CALLING] SendEmail allowed for a {AllowedDomainSuffix} recipient domain");
    return await context.Function.InvokeAsync(context.Arguments, cancellationToken);
  }
}
