namespace RagContextControl;

public sealed class RagOptions
{
  public int TopK { get; init; } = 2;

  public double MinimumSimilarity { get; init; } = 0.78;
}
