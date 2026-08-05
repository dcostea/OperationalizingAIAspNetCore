namespace FakeChatClientTool;

public sealed record FakeChatClientStats(
  int TotalCalls,
  int SuccessfulCalls,
  int FailedCalls,
  int CallsInCurrentRequestWindow, 
  int EstimatedTokensInCurrentWindow, 
  int EstimatedInputTokenCount, 
  int EstimatedOutputTokenCount);
