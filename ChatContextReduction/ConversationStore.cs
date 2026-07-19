using System.Collections.Concurrent;
using Microsoft.Extensions.AI;

namespace ChatContextReduction;

public sealed class ConversationStore
{
  private readonly ConcurrentDictionary<string, Conversation> _conversations = new(StringComparer.Ordinal);

  public async Task<TResult> UseConversationAsync<TResult>(
    string conversationId,
    Func<List<ChatMessage>, CancellationToken, Task<TResult>> action,
    CancellationToken cancellationToken)
  {
    Conversation conversation = _conversations.GetOrAdd(conversationId, static _ => new Conversation());

    await conversation.Gate.WaitAsync(cancellationToken);
    try
    {
      return await action(conversation.Messages, cancellationToken);
    }
    finally
    {
      conversation.Gate.Release();
    }
  }

  public async Task<int> ClearAsync(string conversationId, CancellationToken cancellationToken)
  {
    if (!_conversations.TryGetValue(conversationId, out Conversation? conversation))
    {
      return 0;
    }

    await conversation.Gate.WaitAsync(cancellationToken);
    try
    {
      int removedMessageCount = conversation.Messages.Count;
      conversation.Messages.Clear();
      return removedMessageCount;
    }
    finally
    {
      conversation.Gate.Release();
    }
  }

  private sealed class Conversation
  {
    public List<ChatMessage> Messages { get; } = [];

    public SemaphoreSlim Gate { get; } = new(1, 1);
  }
}
