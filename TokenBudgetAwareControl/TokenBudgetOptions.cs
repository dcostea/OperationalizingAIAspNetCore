namespace TokenBudgetAwareControl;

public sealed record TokenBudgetOptions(
  int TokensPerWindow,
  TimeSpan Window,
  int ReservedOutputTokens,
  int QueueLimit);
