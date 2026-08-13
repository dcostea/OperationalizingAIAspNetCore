using Microsoft.Extensions.AI;
using System.ClientModel;

namespace ProviderAgnosticFallback;

internal sealed class TransientFailureChatClient : IChatClient
{
  public Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    cancellationToken.ThrowIfCancellationRequested();
    throw new DemoClientResultException("The primary provider is unavailable for this demonstration.", 503);
  }

  public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default) => throw new NotSupportedException();

  public object? GetService(Type serviceType, object? serviceKey = null) => null;

  public void Dispose()
  {
  }

  private sealed class DemoClientResultException : ClientResultException
  {
    public DemoClientResultException(string message, int status)
      : base(message)
    {
      Status = status;
    }
  }
}
