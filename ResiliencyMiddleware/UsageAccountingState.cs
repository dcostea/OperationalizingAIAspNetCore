namespace ResiliencyMiddleware;

/// <summary>
/// Thread-safe accumulator for token usage across all accounted calls in the process.
/// Deliberately process-local: the point is observing estimate drift and cumulative
/// consumption during a lesson, not durable metering.
/// </summary>
public sealed class UsageAccountingState
{
  private readonly Lock _lock = new();

  private long _accountedCalls;
  private long _callsWithoutUsage;
  private long _totalEstimatedInputTokens;
  private long _totalActualInputTokens;
  private long _totalActualOutputTokens;

  public void Record(long estimatedInputTokens, long? actualInputTokens, long? actualOutputTokens)
  {
    lock (_lock)
    {
      _accountedCalls++;
      _totalEstimatedInputTokens += estimatedInputTokens;

      if (actualInputTokens is null && actualOutputTokens is null)
      {
        _callsWithoutUsage++;
        return;
      }

      _totalActualInputTokens += actualInputTokens ?? 0;
      _totalActualOutputTokens += actualOutputTokens ?? 0;
    }
  }

  public UsageAccountingSnapshot GetSnapshot()
  {
    lock (_lock)
    {
      return new UsageAccountingSnapshot(
        _accountedCalls,
        _callsWithoutUsage,
        _totalEstimatedInputTokens,
        _totalActualInputTokens,
        _totalActualOutputTokens,
        _totalActualInputTokens + _totalActualOutputTokens,
        _totalEstimatedInputTokens - _totalActualInputTokens);
    }
  }
}

public sealed record UsageAccountingSnapshot(
  long AccountedCalls,
  long CallsWithoutUsage,
  long TotalEstimatedInputTokens,
  long TotalActualInputTokens,
  long TotalActualOutputTokens,
  long TotalActualTokens,
  long CumulativeInputEstimateError);
