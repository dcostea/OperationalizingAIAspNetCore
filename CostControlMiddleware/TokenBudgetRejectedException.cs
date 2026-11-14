namespace CostControlMiddleware;

public sealed class TokenBudgetRejectedException(string message)
  : Exception(message);
