namespace FakeChatClientKit;

public sealed record FakeChatClientStats(
  int TotalCalls, 
  int SuccessfulCalls, 
  int RequestRateLimitedCalls, 
  int TokenRateLimitedCalls, 
  int TransientServerErrorCalls, 
  int NonTransientErrorCalls, 
  int RequestsInCurrentWindow, 
  int EstimatedTokensInCurrentWindow, 
  int EstimatedPromptTokens, 
  int EstimatedCompletionTokens, 
  int InFlight);
