using System.ClientModel;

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
    || ex is ClientResultException { Status: 0 or 408 or 429 } // 0 = no response received
    || ex is ClientResultException client && client.Status >= 500;
}
