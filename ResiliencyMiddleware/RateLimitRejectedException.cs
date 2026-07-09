namespace ResiliencyMiddleware;

/// <summary>
/// Thrown by the client-side rate-limiter middleware when the local outbound budget is
/// exhausted. Unlike a provider-side 429 (<see cref="System.ClientModel.ClientResultException"/>), the inner
/// IChatClient is NEVER invoked when this exception is thrown — the call is rejected
/// entirely on the client, before it would have reached the provider.
/// </summary>
public sealed class RateLimitRejectedException(string message, TimeSpan? retryAfter = null) : Exception(message)
{
  /// <summary>
  /// How long the caller should wait before the local rate-limit window resets, if known.
  /// </summary>
  public TimeSpan? RetryAfter { get; } = retryAfter;
}
