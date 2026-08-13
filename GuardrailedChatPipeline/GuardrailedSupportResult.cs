namespace GuardrailedChatPipeline;

public sealed class GuardrailedSupportResult
{
  public required string Category { get; init; }

  public required double Confidence { get; init; }

  public required string Summary { get; init; }
}
