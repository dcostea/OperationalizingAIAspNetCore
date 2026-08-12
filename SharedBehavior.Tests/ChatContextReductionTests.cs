using ChatContextReduction;
using Microsoft.Extensions.AI;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class ChatContextReductionTests
{
  [Fact]
  public async Task ConversationStore_PreservesMessagesForConversation()
  {
    ConversationStore store = new();

    await store.UseConversationAsync(
      "trimmed:conversation-1",
      (messages, _) =>
      {
        messages.Add(new ChatMessage(ChatRole.User, "First turn"));
        return Task.FromResult(0);
      },
      CancellationToken.None);

    int messageCount = await store.UseConversationAsync(
      "trimmed:conversation-1",
      (messages, _) => Task.FromResult(messages.Count),
      CancellationToken.None);

    Assert.Equal(1, messageCount);
  }

  [Fact]
  public async Task ConversationStore_IsolatesConversationKeys()
  {
    ConversationStore store = new();

    await store.UseConversationAsync(
      "unreduced:conversation-1",
      (messages, _) =>
      {
        messages.Add(new ChatMessage(ChatRole.User, "Only in the baseline"));
        return Task.FromResult(0);
      },
      CancellationToken.None);

    int trimmedMessageCount = await store.UseConversationAsync(
      "trimmed:conversation-1",
      (messages, _) => Task.FromResult(messages.Count),
      CancellationToken.None);

    Assert.Equal(0, trimmedMessageCount);
  }

  [Fact]
  public async Task ConversationStore_FailedOperationDoesNotCommitStagedMessages()
  {
    ConversationStore store = new();
    const string conversationKey = "trimmed:conversation-1";

    await Assert.ThrowsAsync<InvalidOperationException>(() =>
      store.UseConversationAsync<int>(
        conversationKey,
        (_, _) => throw new InvalidOperationException("Provider failed"),
        CancellationToken.None));

    int messageCount = await store.UseConversationAsync(
      conversationKey,
      (messages, _) => Task.FromResult(messages.Count),
      CancellationToken.None);

    Assert.Equal(0, messageCount);
  }

  [Fact]
#pragma warning disable MEAI001
  public async Task MessageCountingReducer_PreservesSystemMessageAndRecentMessages()
  {
    MessageCountingChatReducer reducer = new(targetCount: 2);
    ChatMessage[] history =
    [
      new(ChatRole.System, "System instructions"),
      new(ChatRole.User, "Old question"),
      new(ChatRole.Assistant, "Old answer"),
      new(ChatRole.User, "Recent question"),
      new(ChatRole.Assistant, "Recent answer")
    ];

    List<ChatMessage> reduced =
      [.. await reducer.ReduceAsync(history, CancellationToken.None)];

    Assert.Collection(
      reduced,
      message => Assert.Equal("System instructions", message.Text),
      message => Assert.Equal("Recent question", message.Text),
      message => Assert.Equal("Recent answer", message.Text));
  }
#pragma warning restore MEAI001

  [Fact]
  public async Task ClearAsync_ReturnsRemovedCountAndEmptiesHistory()
  {
    ConversationStore store = new();
    const string conversationKey = "summarized:conversation-1";

    await store.UseConversationAsync(
      conversationKey,
      (messages, _) =>
      {
        messages.Add(new ChatMessage(ChatRole.User, "Question"));
        messages.Add(new ChatMessage(ChatRole.Assistant, "Answer"));
        return Task.FromResult(0);
      },
      CancellationToken.None);

    int removedMessageCount = await store.ClearAsync(
      conversationKey,
      CancellationToken.None);
    int remainingMessageCount = await store.UseConversationAsync(
      conversationKey,
      (messages, _) => Task.FromResult(messages.Count),
      CancellationToken.None);

    Assert.Equal(2, removedMessageCount);
    Assert.Equal(0, remainingMessageCount);
  }
}
