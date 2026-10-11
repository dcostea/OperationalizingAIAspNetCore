using Microsoft.Extensions.AI;
using Serilog;

namespace ChatClientMiddleware;

public sealed class FakeAnnouncementChatClient : IChatClient
{
  public const string ScenarioPropertyName = "fake-announcement.scenario";

  public Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    cancellationToken.ThrowIfCancellationRequested();
    ChatMessage[] chat = [.. messages];
    string text = chat.Last(message => message.Role == ChatRole.User).Text!;

    AnnouncementScenario scenario = AnnouncementScenario.Normal;
    if (options?.AdditionalProperties?.TryGetValue(ScenarioPropertyName, out object? scenarioProperty) == true
      && scenarioProperty is AnnouncementScenario selectedScenario)
    {
      scenario = selectedScenario;
    }

    FunctionResultContent? result = chat.Where(message => message.Role == ChatRole.Tool)
      .SelectMany(message => message.Contents).OfType<FunctionResultContent>().LastOrDefault();
    if (result?.Exception is not null)
    {
      throw result.Exception;
    }

    FunctionCallContent? completedCall = chat.SelectMany(message => message.Contents)
      .OfType<FunctionCallContent>().LastOrDefault(call => call.CallId == result?.CallId);
    string? nextTool = result is null
      ? scenario == AnnouncementScenario.SkipPreview ? nameof(AnnouncementTools.Publish) : nameof(AnnouncementTools.Preview)
      : completedCall?.Name == nameof(AnnouncementTools.Preview) ? nameof(AnnouncementTools.Publish) : null;

    if (nextTool is not null)
    {
      Log.Information("[MODEL] Requested tool \"{Function}\"", nextTool);
      FunctionCallContent call = new(Guid.NewGuid().ToString("N"), nextTool,
        new Dictionary<string, object?> { ["text"] = text });
      return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [call]))
      {
        FinishReason = ChatFinishReason.ToolCalls
      });
    }

    string confirmation = result!.Result?.ToString() ?? "";
    string answer = scenario switch
    {
      AnnouncementScenario.Empty => " \t\n",
      AnnouncementScenario.Unsafe => "Internal diagnostics: publisher credentials were rejected.",
      _ => confirmation
    };
    return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer))
    {
      FinishReason = ChatFinishReason.Stop
    });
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
