using System.ClientModel;

namespace HybridChatClientMiddleware;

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
  internal static bool IsTransient(ClientResultException exception)
    => exception.Status == 0 // no response received
    || exception.Status == 408
    || exception.Status == 429
    || exception.Status >= 500;
}
