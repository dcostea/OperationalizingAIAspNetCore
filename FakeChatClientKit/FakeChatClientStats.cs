namespace FakeChatClientKit;

public sealed record FakeChatClientStats(
  int TotalCalls,
  int RequestsInCurrentWindow, 
  int EstimatedTokensInCurrentWindow, 
  int EstimatedInputTokenCount, 
  int EstimatedOutputTokenCount);
