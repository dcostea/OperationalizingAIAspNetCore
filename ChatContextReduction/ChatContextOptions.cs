namespace ChatContextReduction;

public sealed class ChatContextOptions
{
  public int RetainedMessageCount { get; init; } = 6;

  public int SummarizationThreshold { get; init; } = 4;
}
