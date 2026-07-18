namespace RateLimiting;

public sealed record RateLimiterOptions(
  int PermitLimit,
  TimeSpan Window,
  // Zero rejects excess requests immediately; a positive value allows that many requests to wait.
  int QueueLimit);
