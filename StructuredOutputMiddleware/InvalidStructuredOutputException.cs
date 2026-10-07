namespace StructuredOutputMiddleware;

public sealed class InvalidStructuredOutputException(string message) : Exception(message);
