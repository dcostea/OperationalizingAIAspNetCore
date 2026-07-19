namespace TokenBudgetControl;

public sealed record TokenBudgetOptions(
  int TokensPerWindow,
  TimeSpan Window,
  int MaxOutputTokens,
  int QueueLimit,
  TimeSpan CacheDuration);
