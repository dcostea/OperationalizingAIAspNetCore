namespace ChatClientMiddleware;

/// <summary>
/// Thrown by the circuit-breaker middleware when the circuit is in the Open state
/// and the break duration has not yet elapsed.
/// Callers (or the Fallback middleware, when present) catch this exception to react
/// to the circuit being open without the provider being called.
/// </summary>
public sealed class CircuitOpenException(string message) : Exception(message);
