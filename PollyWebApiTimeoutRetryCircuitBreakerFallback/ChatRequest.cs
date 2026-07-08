namespace WebApiTimeoutRetryCircuitBreakerFallback;

/// <summary>
/// Request body for the chat endpoints. Using a record (instead of a raw string)
/// gives callers a friendly JSON shape: { "message": "..." }.
/// </summary>
public sealed record ChatRequest(string Message);
