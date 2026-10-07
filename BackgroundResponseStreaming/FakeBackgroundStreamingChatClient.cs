using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace BackgroundResponseStreaming;

public sealed class FakeBackgroundStreamingChatClient(
  FakeBackgroundChatClientOptions fakeOptions,
  TimeProvider? timeProvider = null) : IChatClient
{
  private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

  public Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default) =>
    throw new NotSupportedException("This fake demonstrates streaming background responses only.");

  public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    [EnumeratorCancellation] CancellationToken cancellationToken = default)
  {
    cancellationToken.ThrowIfCancellationRequested();
    FakeStreamToken token;
    if (options?.ContinuationToken is FakeStreamToken saved)
    {
      token = saved;
    }
    else if (options?.ContinuationToken is not null)
    {
      throw new InvalidOperationException("This continuation token does not belong to a fake background stream.");
    }
    else
    {
      if (options?.AllowBackgroundResponses != true)
      {
        throw new NotSupportedException("This fake demonstrates background responses only.");
      }

      string prompt = string.Join("\n", messages.Select(message => message.Text));
      string text = $"Fake background streaming response.\n\nYour prompt: {prompt}\n\n"
        + "Stopping the listener does not cancel this job. Resume uses the same response and its saved position.";
      token = new(text, clock.GetUtcNow(), 0);
      yield return new ChatResponseUpdate { ContinuationToken = token };
    }

    while (token.Offset < token.Text.Length)
    {
      int end = Math.Min(token.Offset + fakeOptions.StreamingChunkSize, token.Text.Length);
      if (end < token.Text.Length
        && char.IsHighSurrogate(token.Text[end - 1])
        && char.IsLowSurrogate(token.Text[end]))
      {
        end++;
      }

      DateTimeOffset availableAt = token.StartedAt.AddMilliseconds(
        (double)fakeOptions.CompletionDelayMs * end / token.Text.Length);
      TimeSpan delay = availableAt - clock.GetUtcNow();
      if (delay > TimeSpan.Zero)
      {
        await Task.Delay(delay, clock, cancellationToken);
      }

      string chunk = token.Text[token.Offset..end];
      token = new(token.Text, token.StartedAt, end);
      yield return new ChatResponseUpdate(ChatRole.Assistant, chunk) { ContinuationToken = token };
    }

    cancellationToken.ThrowIfCancellationRequested();
    yield return new ChatResponseUpdate { FinishReason = ChatFinishReason.Stop };
  }

  public object? GetService(Type serviceType, object? serviceKey = null) =>
    serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

  public void Dispose() { }

  private sealed class FakeStreamToken(
    string text,
    DateTimeOffset startedAt,
    int offset) : ResponseContinuationToken
  {
    public string Text { get; } = text;
    public DateTimeOffset StartedAt { get; } = startedAt;
    public int Offset { get; } = offset;
  }
}
