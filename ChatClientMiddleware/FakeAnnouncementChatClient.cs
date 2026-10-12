using Microsoft.Extensions.AI;
using Serilog;

namespace ChatClientMiddleware;

public sealed class FakeAnnouncementChatClient : IChatClient
{
  private readonly Func<IReadOnlyList<ChatMessage>, ChatResponse> createResponse;

  public FakeAnnouncementChatClient() : this(messages =>
    TextResponse(messages.Last(message => message.Role == ChatRole.User).Text!))
  {
  }

  public FakeAnnouncementChatClient(Func<IReadOnlyList<ChatMessage>, ChatResponse> createResponse) =>
    this.createResponse = createResponse;

  public Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    cancellationToken.ThrowIfCancellationRequested();
    ChatMessage[] chat = [.. messages];

    FunctionResultContent? result = chat.Where(message => message.Role == ChatRole.Tool)
      .SelectMany(message => message.Contents).OfType<FunctionResultContent>().LastOrDefault();
    if (result?.Exception is not null)
    {
      throw result.Exception;
    }

    return Task.FromResult(createResponse(chat));
  }

  public static ChatResponse TextResponse(string text) =>
    new(new ChatMessage(ChatRole.Assistant, text))
    {
      FinishReason = ChatFinishReason.Stop
    };

  public static ChatResponse ToolCallResponse(string toolName, string text)
  {
    Log.Information("[TOOL CALL] \"{Tool}\" requested", toolName);
    FunctionCallContent call = new(Guid.NewGuid().ToString("N"), toolName,
      new Dictionary<string, object?> { ["text"] = text });
    return new ChatResponse(new ChatMessage(ChatRole.Assistant, [call]))
    {
      FinishReason = ChatFinishReason.ToolCalls
    };
  }

  public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default) => throw new NotSupportedException();

  public object? GetService(Type serviceType, object? serviceKey = null) => null;

  public void Dispose()
  {
  }
}
