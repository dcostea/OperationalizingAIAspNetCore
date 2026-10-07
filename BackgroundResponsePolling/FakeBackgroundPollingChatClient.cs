using Microsoft.Extensions.AI;

namespace BackgroundResponsePolling;

public sealed class FakeBackgroundPollingChatClient(
  FakeBackgroundChatClientOptions fakeOptions,
  TimeProvider? timeProvider = null) : IChatClient
{
  private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

  public Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    cancellationToken.ThrowIfCancellationRequested();

    if (options?.ContinuationToken is FakeContinuationToken token)
    {
      return Task.FromResult(clock.GetUtcNow() < token.ReadyAt
        ? new ChatResponse { ContinuationToken = token }
        : new ChatResponse(new ChatMessage(ChatRole.Assistant, token.Text)));
    }
    if (options?.ContinuationToken is not null)
    {
      throw new InvalidOperationException("This continuation token does not belong to the fake provider.");
    }
    if (options?.AllowBackgroundResponses != true)
    {
      throw new NotSupportedException("This fake demonstrates background responses only.");
    }

    string prompt = string.Join("\n", messages.Select(message => message.Text));
    string text = $"Fake background response completed.\n\nYour prompt: {prompt}\n\n"
      + "The initial POST returned before this result was ready. "
      + "Polling retrieved the final answer without holding the original HTTP request open.";
    return Task.FromResult(new ChatResponse
    {
      ContinuationToken = new FakeContinuationToken(
        text,
        clock.GetUtcNow().AddMilliseconds(fakeOptions.CompletionDelayMs))
    });
  }

  public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default) =>
    throw new NotSupportedException("This fake demonstrates polling, not streaming.");

  public object? GetService(Type serviceType, object? serviceKey = null) =>
    serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

  public void Dispose() { }

  private sealed class FakeContinuationToken(string text, DateTimeOffset readyAt) : ResponseContinuationToken
  {
    public string Text { get; } = text;
    public DateTimeOffset ReadyAt { get; } = readyAt;
  }
}
