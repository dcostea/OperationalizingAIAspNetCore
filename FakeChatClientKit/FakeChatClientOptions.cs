namespace FakeChatClientKit;

public sealed record FakeChatClientOptions(
  FakeChatClientScenario Scenario = FakeChatClientScenario.None,
  int LatencyMs = 0,
  // Delay applied only by the SlowResponse scenario. Kept distinct from LatencyMs so a
  // slow response is always noticeably slower than the baseline latency, not the same speed.
  int SlowLatencyMs = 10_000,
  int RequestLimitPerMinute = 0,
  int RequestEvaluationWindowSeconds = 60,
  int TokenLimit = 0,
  TimeSpan? TokenEvaluationWindow = null,
  double FailureProbability = 0,
  string DefaultAssistantResponseTemplate = "Fake answer to: '{0}'. Request {1} was accepted.")
{
  // TimeSpan.FromMinutes(1) is not a compile-time constant, so it cannot be a parameter
  // default. Expose it as a computed fallback instead so the raw parameter can stay optional.
  public TimeSpan EffectiveTokenEvaluationWindow => TokenEvaluationWindow ?? TimeSpan.FromMinutes(1);
}
