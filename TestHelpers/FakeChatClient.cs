namespace TestHelpers;

using Microsoft.Extensions.AI;

/*
That gives you a predictable “every third call fails” pattern that is perfect for load tests and retry demonstrations. 
 */

public sealed class FakeChatClient : IChatClient
{
  private int _callCount;

  public async Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    await Task.Delay(300, cancellationToken);

    var callNumber = Interlocked.Increment(ref _callCount);

    if (callNumber % 3 == 0)
    {
      throw new FakeRateLimitException("Simulated provider 429.");
    }

    return new ChatResponse(new[]
    {
      new ChatMessage(ChatRole.Assistant, $"Fake response for call {callNumber}.")
    });
  }

  public object? GetService(Type serviceType, object? serviceKey = null) => null;

  public void Dispose() { }

  public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
  {
    throw new NotImplementedException();
  }
}
