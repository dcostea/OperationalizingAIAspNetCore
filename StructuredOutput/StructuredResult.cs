namespace StructuredOutput;

public sealed record StructuredResult
{
  public required string Category { get; init; }
  public required string Summary { get; init; }
}
