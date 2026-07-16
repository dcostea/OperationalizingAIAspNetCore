using System.ClientModel;

namespace ResiliencyMiddleware;

/// <summary>
/// Shared classification of <see cref="ClientResultException"/> instances that represent
/// transient (retryable) provider faults, as opposed to permanent failures that should
/// propagate immediately.
///
/// Used by the ShouldHandle predicates of UseRetry, UseCircuitBreaker and UseFallback.
///
/// Unlike the hand-rolled ChatClientMiddleware classifier there is no TimeoutException
/// case here: in the Polly-powered middleware a timeout surfaces as Polly's
/// TimeoutRejectedException, which each strategy handles explicitly in its predicate.
/// </summary>
internal static class TransientFaultClassifier
{
  /// <summary>
  /// OpenAI's error_code for a billing/quota failure. Reused for both HTTP status 429 (this
  /// classifier's insufficient_quota carve-out) and 400 context_length_exceeded (already
  /// covered by the non-transient default below, since 400 never matches the transient list).
  /// </summary>
  private const string InsufficientQuotaErrorCode = "insufficient_quota";

  internal static bool IsTransient(ClientResultException exception)
  {
    // Status 429 is reused by OpenAI for two very different incidents:
    //   - rate_limit_error   -> retryable, back off and try again.
    //   - insufficient_quota -> NOT retryable, the caller's billing quota is exhausted and
    //     no amount of retrying will change that; the fix is on the billing side.
    // A real caller distinguishes these by parsing the response body's error.code field.
    // The fake provider embeds the same error_code text in the exception message so this
    // predicate can make the identical distinction without needing a richer exception type.
    if (exception.Status == 429 && exception.Message.Contains(InsufficientQuotaErrorCode, StringComparison.Ordinal))
    {
      return false;
    }

    return exception.Status == 0 // no response received
      || exception.Status == 408
      || exception.Status == 429
      || exception.Status >= 500;
  }
}
