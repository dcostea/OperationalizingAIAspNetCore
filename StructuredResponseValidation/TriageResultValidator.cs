namespace StructuredResponseValidation;

public static class TriageResultValidator
{
  private static readonly string[] AllowedCategories = ["Billing", "Technical", "Account", "Other"];

  public static List<string> Validate(TriageResult result, string originalMessage)
  {
    List<string> violations = [];

    if (string.IsNullOrWhiteSpace(result.Category))
    {
      violations.Add("category_required");
    }
    else if (!AllowedCategories.Contains(result.Category, StringComparer.OrdinalIgnoreCase))
    {
      violations.Add("category_not_allowed");
    }

    if (!double.IsFinite(result.Confidence))
    {
      violations.Add("confidence_not_finite");
    }
    else if (result.Confidence is < 0.0 or > 1.0)
    {
      violations.Add("confidence_out_of_range");
    }

    if (string.IsNullOrWhiteSpace(result.Summary))
    {
      violations.Add("summary_required");
    }
    else if (string.Equals(result.Summary.Trim(), originalMessage.Trim(), StringComparison.OrdinalIgnoreCase))
    {
      violations.Add("summary_echoes_input");
    }

    return violations;
  }
}
