namespace RateLimiting;

public sealed record ClientRateLimiterOptions(
  int PermitLimit,
  TimeSpan Window,
  int QueueLimit);
