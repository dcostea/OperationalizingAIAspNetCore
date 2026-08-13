using Microsoft.Extensions.AI;
using System.Text.Json;

namespace GuardrailedChatPipeline;

public static class GuardrailedOutputMiddleware
{
  public const string SafeResponse = "The support response could not be verified. Please contact a support specialist.";

  private static readonly string[] AllowedCategories = ["Billing", "Technical", "Account", "Other"];
  private static readonly string[] ProhibitedTerms = ["system instruction", "customer secret"];

  public static async Task<ChatResponse> ApplyAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);

    if (!TryValidate(response.Text, out GuardrailedSupportResult? result, out string violationCode))
    {
      response.AdditionalProperties ??= [];
      response.AdditionalProperties["guardrail.outcome"] = "replaced";
      response.AdditionalProperties["guardrail.violation"] = violationCode;

      return new ChatResponse(new ChatMessage(ChatRole.Assistant, SafeResponse))
      {
        FinishReason = response.FinishReason,
        Usage = response.Usage,
        AdditionalProperties = response.AdditionalProperties
      };
    }

    response.AdditionalProperties ??= [];
    response.AdditionalProperties["guardrail.outcome"] = "allowed";
    response.AdditionalProperties["guardrail.category"] = result!.Category;
    return response;
  }

  public static bool TryValidate(
    string responseText,
    out GuardrailedSupportResult? result,
    out string violationCode)
  {
    try
    {
      result = JsonSerializer.Deserialize<GuardrailedSupportResult>(responseText,
        new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }
    catch (JsonException)
    {
      result = null;
      violationCode = "malformed_output";
      return false;
    }

    if (result is null)
    {
      violationCode = "missing_output";
      return false;
    }

    if (string.IsNullOrWhiteSpace(result.Category) ||
        !AllowedCategories.Contains(result.Category, StringComparer.OrdinalIgnoreCase))
    {
      violationCode = "category_not_allowed";
      return false;
    }

    if (!double.IsFinite(result.Confidence) || result.Confidence is < 0.0 or > 1.0)
    {
      violationCode = "confidence_out_of_range";
      return false;
    }

    if (string.IsNullOrWhiteSpace(result.Summary))
    {
      violationCode = "summary_required";
      return false;
    }

    string summary = result.Summary;
    if (ProhibitedTerms.Any(term => summary.Contains(term, StringComparison.OrdinalIgnoreCase)))
    {
      violationCode = "prohibited_content";
      return false;
    }

    violationCode = string.Empty;
    return true;
  }
}
