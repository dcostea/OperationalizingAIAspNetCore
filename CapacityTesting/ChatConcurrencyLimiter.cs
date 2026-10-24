namespace CapacityTesting;

public sealed class ChatConcurrencyLimiter(int maxConcurrency) : IDisposable
{
  private readonly Lock _sync = new();
  private SemaphoreSlim _permits = new(maxConcurrency, maxConcurrency);
  private int _maxConcurrency = maxConcurrency;

  public int MaxConcurrency
  {
    get { lock (_sync) return _maxConcurrency; }
  }

  public int CurrentCount
  {
    get { lock (_sync) return _permits.CurrentCount; }
  }

  public bool TryEnter(CancellationToken cancellationToken)
  {
    lock (_sync) return _permits.Wait(0, cancellationToken);
  }

  public void Release(int count = 1)
  {
    lock (_sync) _permits.Release(count);
  }

  public bool TryConfigure(int maxConcurrency)
  {
    lock (_sync)
    {
      // Never replace the semaphore while a chat call holds one of its permits.
      if (_permits.CurrentCount != _maxConcurrency) return false;
      if (_maxConcurrency == maxConcurrency) return true;

      SemaphoreSlim replacement = new(maxConcurrency, maxConcurrency);
      _permits.Dispose();
      _permits = replacement;
      _maxConcurrency = maxConcurrency;
      return true;
    }
  }

  public void Dispose()
  {
    lock (_sync) _permits.Dispose();
  }
}
