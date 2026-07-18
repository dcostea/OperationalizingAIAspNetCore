namespace TokenBudgetControl;

public sealed record TokenBudgetOptions(
  int TokensPerWindow,
  TimeSpan Window,
  int ReservedOutputTokens,
  // Zero rejects excess requests immediately; a positive value allows that many requests to wait.
  int QueueLimit);
