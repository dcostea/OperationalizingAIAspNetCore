namespace FakeChatClientTool;

public sealed record FakeChatClientOptions(
  FakeChatClientScenario Scenario = FakeChatClientScenario.None,
  int LatencyMs = 0,
  // Delay applied only by the SlowResponse scenario. Kept distinct from LatencyMs so a
  // slow response is always noticeably slower than the baseline latency, not the same speed.
  int SlowLatencyMs = 3_000,
  int RequestPermitLimit = 0,
  TimeSpan? RequestWindow = null,
  // Number of requests after which the CyclicServerError scenario allows one success
  // through, so the circuit can eventually recover: CLOSED → OPEN → HALF-OPEN → CLOSED.
  int CyclicInterval = 4,
  int TokenLimit = 0,
  // Optional configured window for the TokenRateLimited scenario. When omitted, the fake
  // provider uses a one-minute window through EffectiveTokenEvaluationWindow.
  TimeSpan? TokenEvaluationWindow = null,
  double Randomness = 0.5,
  // Number of characters kept from the generated answer when TruncatedResponse simulates
  // the provider stopping early because it hit its max-output-tokens limit.
  int TruncatedResponseCharacterLimit = 20,
  // Used only by GetStreamingResponseAsync. It delays each streamed chunk to simulate
  // tokens/words arriving incrementally instead of the whole response at once.
  int StreamingChunkDelayMs = 25)
{
  // TimeSpan.FromMinutes(1) cannot be used as an optional constructor argument.
  public TimeSpan EffectiveRequestWindow => RequestWindow ?? TimeSpan.FromMinutes(1);
  public TimeSpan EffectiveTokenEvaluationWindow => TokenEvaluationWindow ?? TimeSpan.FromMinutes(1);
}
