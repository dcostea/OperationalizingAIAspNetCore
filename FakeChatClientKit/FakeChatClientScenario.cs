namespace FakeChatClientKit;

public enum FakeChatClientScenario
{
  None = 0,
  RequestRateLimited = 1,
  TokenRateLimited = 2,
  SlowResponse = 3,
  TransientServerError = 4,
  NonTransientError = 5,
  IntermittentServerError = 6,
  RandomServerError = 7
}
