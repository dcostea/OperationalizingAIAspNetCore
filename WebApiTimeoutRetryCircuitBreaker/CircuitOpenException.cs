namespace WebApiCircuitBreaker;

/// <summary>
/// Thrown by the circuit-breaker middleware when the circuit is in the Open state
/// and the break duration has not yet elapsed.
/// Program.cs catches this exception and returns 503 Service Unavailable.
/// </summary>
public sealed class CircuitOpenException(string message) : Exception(message);
