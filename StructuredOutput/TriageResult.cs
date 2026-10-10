namespace StructuredOutput;

public sealed record TriageResult
{
  public required string Category { get; init; }
  public required string Summary { get; init; }
}
