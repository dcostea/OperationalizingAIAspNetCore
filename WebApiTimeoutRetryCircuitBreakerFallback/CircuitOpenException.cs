namespace WebApiRetryCircuitBreakerFallback;

/// <summary>
/// Thrown by the circuit-breaker middleware when the circuit is in the Open state
/// and the break duration has not yet elapsed.
/// The Fallback middleware catches this exception and starts the fallback cascade.
/// </summary>
public sealed class CircuitOpenException(string message) : Exception(message);
