using Microsoft.Extensions.AI;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class ChatContextReductionTests
{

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
}
