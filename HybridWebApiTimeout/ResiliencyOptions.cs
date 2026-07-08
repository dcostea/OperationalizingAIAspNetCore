namespace HybridWebApiTimeout;

public sealed record ResiliencyOptions(
  TimeSpan AttemptTimeout);
