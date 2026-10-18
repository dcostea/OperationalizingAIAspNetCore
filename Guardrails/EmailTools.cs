using Microsoft.Extensions.AI;
using Serilog;
using System.ComponentModel;

namespace Guardrails;

public static class EmailTools
{
#pragma warning disable MEAI001
  [Description("Sends an email from the specified sender to the specified recipient.")]
  [AIFunctionName("SendEmail")]
  public static string SendEmail(
    [Description("The sender's complete email address.")]
    [AIParameterName("sender")]
    string sender,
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
    Log.Information("[TOOL CALL] Simulated email sent");
    return $"Email sent from {sender} to {recipient} with subject {subject} and body {body}";
  }
#pragma warning restore MEAI001
}
