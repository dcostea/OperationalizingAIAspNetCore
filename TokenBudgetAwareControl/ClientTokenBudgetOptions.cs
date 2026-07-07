namespace TokenBudgetAwareControl;

public sealed record ClientTokenBudgetOptions(
  int TokensPerWindow,
  TimeSpan Window,
  int ReservedOutputTokens,
  int QueueLimit);
