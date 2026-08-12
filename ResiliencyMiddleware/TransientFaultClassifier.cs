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
  // Mirrors the OpenAI API error payload field `error.code`. Exception.Data is the
  // transport used by this sample because ClientResultException has no error-code property.
  private const string ErrorCodeDataKey = "error.code";
  private const string InsufficientQuotaErrorCode = "insufficient_quota";

  internal static bool IsTransient(ClientResultException exception)
  {
    if (exception.Status == 429
      && string.Equals(
        exception.Data[ErrorCodeDataKey] as string,
        InsufficientQuotaErrorCode,
        StringComparison.Ordinal))
    {
      return false;
    }

    return exception.Status is 408 or 429 or 500 or 502 or 503 or 504;
  }
}
