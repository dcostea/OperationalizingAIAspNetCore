namespace FakeChatClientKit;

public sealed class FakeChatClientOptions
{
  public FakeChatClientScenario Scenario { get; set; }

  public int LatencyMs { get; set; }

  public int RequestLimitPerMinute { get; set; }

  public int RequestEvaluationWindowSeconds { get; set; }

  public int TokenLimit { get; set; }

  public double FailureProbability { get; set; } = 0.5;

  public string DefaultAssistantResponseTemplate { get; set; } = "Fake answer to: '{0}'. Request {1} was accepted.";
}
