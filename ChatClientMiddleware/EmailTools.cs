using Microsoft.Extensions.AI;
using Serilog;
using System.ComponentModel;

namespace ChatClientMiddleware;

public static class EmailTools
{
#pragma warning disable MEAI001
  [Description("Sends an email to the specified recipient.")]
  [AIFunctionName("SendEmail")]
  public static string SendEmail(
    [Description("The recipient's complete email address.")]
    [AIParameterName("recipient")]
    string recipient,
    [Description("The email subject.")]
    [AIParameterName("subject")]
    string subject,
    [Description("The email body.")]
    [AIParameterName("body")]
    string body)
  {
    Log.Information("[TOOL: SEND EMAIL] Simulated email sent");
    return $"Email sent to {recipient} with subject {subject} and body {body}.";
  }
#pragma warning restore MEAI001
}
