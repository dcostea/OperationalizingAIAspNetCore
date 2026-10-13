using Microsoft.Extensions.Options;

namespace ScalingAndDeployment;

public sealed class ProviderCapacity
{
  private readonly SemaphoreSlim _permits;

  public ProviderCapacity(IOptions<ProviderSimulatorOptions> options)
  {
    _permits = new SemaphoreSlim(options.Value.MaxConcurrency, options.Value.MaxConcurrency);
  }

  public bool TryAcquire() => _permits.Wait(0);

  public void Release() => _permits.Release();
}
