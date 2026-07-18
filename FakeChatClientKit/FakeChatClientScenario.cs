namespace FakeChatClientKit;

public enum FakeChatClientScenario
{
  None = 0,
  SlowResponse = 1,
  RandomServerError = 2,
  CyclicServerError = 3,
  RequestRateLimited = 4,
  TokenRateLimited = 5,
  TruncatedResponse = 6,
  InsufficientQuota = 7,
  ContentFilteredResponse = 9,
  ServiceUnavailable = 8,
}
