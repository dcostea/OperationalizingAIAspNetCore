using Anthropic.Exceptions;
using System.ClientModel;
using System.Net;
using Microsoft.Extensions.AI;

namespace ProviderFallback;

public sealed class FallbackChatClient(IServiceProvider services, string internetProvider) : IChatClient
{
  private const string SelectionKey = "fallback.selection";
  private readonly ILogger<FallbackChatClient> logger =
    services.GetRequiredService<ILogger<FallbackChatClient>>();
  private readonly (string Key, string Provider, string Location)[] stages =
  [
    ("INTERNET", internetProvider, "internet"),
    ("LAN", "Ollama", "local-network"),
    ("IN_PROCESS", "ONNX", "in-process")
  ];

  public async Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    DemoScenario scenario = (options as FallbackChatOptions)?.Scenario ?? DemoScenario.Normal;

    logger.LogInformation("[PORTABILITY] Scenario: {Scenario}", scenario);
    for (int index = 0; index < stages.Length; index++)
    {
      cancellationToken.ThrowIfCancellationRequested();
      var stage = stages[index];
      if ((int)scenario > index)
      {
        logger.LogInformation("[STAGE {Stage}] {Provider} / {Location}: SIMULATED UNAVAILABLE",
          index + 1, stage.Provider, stage.Location);
        continue;
      }

      IChatClient client = services.GetRequiredKeyedService<IChatClient>(stage.Key);
      logger.LogInformation("[STAGE {Stage}] {Provider} / {Location}: CALL",
        index + 1, stage.Provider, stage.Location);

      try
      {
        ChatResponse response = await client.GetResponseAsync(messages, options, cancellationToken);
        response.AdditionalProperties ??= [];
        response.AdditionalProperties[SelectionKey] = new FallbackSelection(
          stage.Provider, stage.Location, index > 0);
        logger.LogInformation("[ANSWER] {Provider} / {Location}; fallback={Fallback}",
          stage.Provider, stage.Location, index > 0);
        return response;
      }
      catch (Exception exception) when (
        !cancellationToken.IsCancellationRequested && IsUnavailable(exception))
      {
        logger.LogWarning("[STAGE {Stage}] {Provider}: UNAVAILABLE; trying next provider",
          index + 1, stage.Provider);
      }
    }

    throw new NoProviderAvailableException();
  }

  public static FallbackSelection GetSelection(ChatResponse response) =>
    response.AdditionalProperties?.TryGetValue(SelectionKey, out object? value) == true
      && value is FallbackSelection selection
        ? selection
        : throw new InvalidOperationException("The response does not identify its provider.");

  public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default) =>
    throw new NotSupportedException("This sample demonstrates non-streaming provider fallback.");

  public object? GetService(Type serviceType, object? serviceKey = null) =>
    serviceType == typeof(FallbackChatClient) ? this : null;

  public void Dispose() { }

  private static bool IsUnavailable(Exception exception) =>
    exception switch
    {
      ClientResultException openAi => openAi.Status <= 0 || openAi.Status == 408 || openAi.Status >= 500,
      AnthropicApiException anthropic =>
        anthropic.StatusCode == HttpStatusCode.RequestTimeout || (int)anthropic.StatusCode >= 500,
      HttpRequestException http =>
        http.StatusCode is null or HttpStatusCode.RequestTimeout || (int)http.StatusCode >= 500,
      AnthropicIOException or TimeoutException or OperationCanceledException => true,
      _ => false
    };

}
