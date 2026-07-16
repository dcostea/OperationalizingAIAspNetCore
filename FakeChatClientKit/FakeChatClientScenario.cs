namespace FakeChatClientKit;

public enum FakeChatClientScenario
{
  None = 0,
  SlowResponse = 1,
  RandomServerError = 2,
  CyclicServerError = 3,
  RequestRateLimited = 4,
  TokenRateLimited = 5,
  NoResponse = 6,
  TruncatedResponse = 7
}
