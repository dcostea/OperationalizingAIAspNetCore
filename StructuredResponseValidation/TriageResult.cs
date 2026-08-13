using System.ComponentModel;

namespace StructuredResponseValidation;

public sealed class TriageResult
{
  [Description("One of: Billing, Technical, Account, Other")]
  public required string Category { get; set; }

  [Description("Confidence between 0.0 and 1.0")]
  public required double Confidence { get; set; }

  [Description("One-sentence summary of the user's issue, in the assistant's own words")]
  public required string Summary { get; set; }
}
