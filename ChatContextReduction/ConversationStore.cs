using System.Collections.Concurrent;
using Microsoft.Extensions.AI;

namespace ChatContextReduction;

public sealed class ConversationStore
{
  private readonly ConcurrentDictionary<string, List<ChatMessage>> _conversations = new(StringComparer.Ordinal);

  public Task<TResult> UseConversationAsync<TResult>(
    string conversationId,
    Func<List<ChatMessage>, CancellationToken, Task<TResult>> action,
    CancellationToken cancellationToken)
  {
    List<ChatMessage> messages = _conversations.GetOrAdd(conversationId, static _ => []);
    return action(messages, cancellationToken);
  }

  public Task<int> ClearAsync(string conversationId, CancellationToken cancellationToken)
  {
    cancellationToken.ThrowIfCancellationRequested();

    if (!_conversations.TryGetValue(conversationId, out List<ChatMessage>? messages))
    {
      return Task.FromResult(0);
    }

    int removedMessageCount = messages.Count;
    messages.Clear();
    return Task.FromResult(removedMessageCount);
  }
}
