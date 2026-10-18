using Microsoft.Extensions.Caching.Distributed;
using Serilog;

namespace ResponseCache;

public sealed class LoggingDistributedCache(IDistributedCache cache) : IDistributedCache
{
  public byte[]? Get(string key)
  {
    byte[]? value = cache.Get(key);
    LogLookup(value);
    return value;
  }

  public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
  {
    byte[]? value = await cache.GetAsync(key, token);
    LogLookup(value);
    return value;
  }

  public void Refresh(string key) => cache.Refresh(key);

  public Task RefreshAsync(string key, CancellationToken token = default) =>
    cache.RefreshAsync(key, token);

  public void Remove(string key) => cache.Remove(key);

  public Task RemoveAsync(string key, CancellationToken token = default) =>
    cache.RemoveAsync(key, token);

  public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
  {
    cache.Set(key, value, options);
    Log.Information("[RESPONSE CACHE] SAVED — OpenAI response stored in the distributed cache.");
  }

  public async Task SetAsync(
    string key,
    byte[] value,
    DistributedCacheEntryOptions options,
    CancellationToken token = default)
  {
    await cache.SetAsync(key, value, options, token);
    Log.Information("[RESPONSE CACHE] SAVED — OpenAI response stored in the distributed cache.");
  }

  private static void LogLookup(byte[]? value)
  {
    if (value is null)
    {
      Log.Information("[RESPONSE CACHE] MISS — OpenAI will be called.");
    }
    else
    {
      Log.Information("[RESPONSE CACHE] HIT — cached response returned; OpenAI skipped.");
    }
  }
}