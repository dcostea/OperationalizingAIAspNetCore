namespace RateLimiting;

public sealed record RateLimiterOptions(
  int PermitLimit,
  TimeSpan Window,
  int QueueLimit);
