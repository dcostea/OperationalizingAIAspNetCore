namespace FakeChatClientKit;

public sealed record FakeChatClientOptions(
  string ProviderName = "Fake provider",
  FakeChatClientScenario Scenario = FakeChatClientScenario.None,
  int LatencyMs = 0,
  // Delay applied only by the SlowResponse scenario. Kept distinct from LatencyMs so a
  // slow response is always noticeably slower than the baseline latency, not the same speed.
  int SlowLatencyMs = 3_000,
  int RequestLimitPerMinute = 0,
  int RequestEvaluationWindowSeconds = 60,
  // Number of requests after which the CyclicServerError scenario allows one success
  // through, so the circuit can eventually recover: CLOSED → OPEN → HALF-OPEN → CLOSED.
  int CyclicInterval = 4,
  int TokenLimit = 0,
  TimeSpan? TokenEvaluationWindow = null,
  double Randomness = 0.5,
  string ResponseTemplate = "'{0}'",
  // Number of characters kept from the generated answer when TruncatedResponse simulates
  // the provider stopping early because it hit its max-output-tokens limit.
  int TruncatedResponseCharacterLimit = 20,
  // Delay applied between each streamed chunk, to simulate tokens/words arriving incrementally
  // instead of the whole response showing up at once.
  int StreamingChunkDelayMs = 25)
{
  // TimeSpan.FromMinutes(1) is not a compile-time constant, so it cannot be a parameter
  // default. Expose it as a computed fallback instead so the raw parameter can stay optional.
  public TimeSpan EffectiveTokenEvaluationWindow => TokenEvaluationWindow ?? TimeSpan.FromMinutes(1);
}
