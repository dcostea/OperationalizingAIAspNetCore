using System.Text.RegularExpressions;

namespace ChatClientMiddleware;

internal static partial class EmailAddressRedactor
{
  public static string Redact(string text) => Pattern().Replace(text, "[MASKED-EMAIL]");

  [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b")]
  private static partial Regex Pattern();
}
