using System.ClientModel;
using System.Net;
using Microsoft.Extensions.AI;
using Serilog;

namespace ProviderFallback;

public sealed class FallbackChatClient(IServiceProvider services) : IChatClient
{
  private const string SelectionKey = "fallback.selection";
  // Preserve one portable contract while stepping through internet, local-network, and in-process locations.
  private readonly (string Key, string Provider, string Location)[] stages =
  [
    ("INTERNET", "OpenAI", "internet"),
    ("LAN", "Ollama", "local-network"),
    ("IN_PROCESS", "ONNX", "in-process")
  ];

  public async Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    FallbackStage scenario = (options as FallbackChatOptions)?.Scenario ?? FallbackStage.Normal;
    List<string> route = [];

    Log.Information("[PORTABILITY] Scenario: {Scenario}", scenario);
    for (int index = 0; index < stages.Length; index++)
    {
      cancellationToken.ThrowIfCancellationRequested();
      var stage = stages[index];
      if ((int)scenario > index)
      {
        // Simulate location failure without resolving or calling the skipped provider.
        Log.Information("[STAGE {Stage}] {Provider} / {Location}: SIMULATED UNAVAILABLE",
          index + 1, stage.Provider, stage.Location);
        route.Add($"{stage.Provider} [SKIPPED]");
        continue;
      }

      Log.Information("[STAGE {Stage}] {Provider} / {Location}: CALL",
        index + 1, stage.Provider, stage.Location);
      // Resolve lazily so only the reached stage needs usable configuration and model resources.
      IChatClient client = services.GetRequiredKeyedService<IChatClient>(stage.Key);

      try
      {
        ChatResponse response = await client.GetResponseAsync(messages, options, cancellationToken);
        response.AdditionalProperties ??= [];
        response.AdditionalProperties[SelectionKey] = new FallbackSelection(
          stage.Provider, stage.Location, index > 0);
        Log.Information("[ANSWER] {Provider} / {Location}; fallback={Fallback}",
          stage.Provider, stage.Location, index > 0);
        route.Add($"{stage.Provider} [ANSWER]");
        Log.Information("[FALLBACK ROUTE] {Route:l}", string.Join(" --> ", route));
        return response;
      }
      // Advance only for classified provider unavailability, never caller cancellation or application errors.
      catch (Exception exception) when (
        !cancellationToken.IsCancellationRequested && IsUnavailable(exception))
      {
        Log.Warning("[STAGE {Stage}] {Provider}: UNAVAILABLE; trying next provider",
          index + 1, stage.Provider);
        route.Add($"{stage.Provider} [FAILED]");
      }
    }

    Log.Warning("[FALLBACK ROUTE] {Route:l} --> 503", string.Join(" --> ", route));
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
      HttpRequestException http =>
        http.StatusCode is null or HttpStatusCode.RequestTimeout || (int)http.StatusCode >= 500,
      TimeoutException or OperationCanceledException => true,
      _ => false
    };

}
