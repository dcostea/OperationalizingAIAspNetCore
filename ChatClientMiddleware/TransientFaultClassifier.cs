using System.Net;

namespace ChatClientMiddleware;

/// <summary>
/// Shared classification of exceptions that represent transient (retryable) provider
/// faults, as opposed to permanent failures that should propagate immediately.
///
/// Used by UseRetry to decide whether a failure is worth retrying, and by
/// UseCircuitBreaker / UseFallback to decide whether a failure counts toward the
/// circuit's failure threshold or should trigger graceful degradation.
/// </summary>
internal static class TransientFaultClassifier
{
  internal static bool IsTransient(Exception ex)
    => ex is TimeoutException
    || ex is HttpRequestException { StatusCode: null or HttpStatusCode.TooManyRequests }
    || ex is HttpRequestException http && (int)http.StatusCode! >= 500;
}
