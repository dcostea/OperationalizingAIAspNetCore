using System.ClientModel;
using System.Net;
using Microsoft.Extensions.AI;
using Serilog;

namespace ProviderFallback;

public sealed class FallbackChatClient(IServiceProvider services) : IChatClient
{
  private const string SelectionKey = "fallback.selection";

  private readonly ProviderCandidate[] providers =
  [
    new("INTERNET", "OpenAI", "internet"),
    new("LAN", "Ollama", "local-network"),
    new("IN_PROCESS", "ONNX", "in-process")
  ];

  public async Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    FallbackScenario scenario = (options as FallbackChatOptions)?.Scenario ?? FallbackScenario.Normal;
    List<string> route = [];

    Log.Information("[PORTABILITY] Scenario: {Scenario}", scenario);
    for (int index = 0; index < providers.Length; index++)
    {
      cancellationToken.ThrowIfCancellationRequested();
      ProviderCandidate provider = providers[index];
      if ((int)scenario > index)
      {
        // Simulate location failure without resolving or calling the skipped provider.
        Log.Information("[PROVIDER {ProviderNumber}] {Provider} / {Location}: SIMULATED UNAVAILABLE",
          index + 1, provider.Name, provider.Location);
        route.Add($"{provider.Name} [SKIPPED]");
        continue;
      }

      Log.Information("[PROVIDER {ProviderNumber}] {Provider} / {Location}: CALL",
        index + 1, provider.Name, provider.Location);
      // Resolve lazily so only the reached provider needs usable configuration and model resources.
      IChatClient client = services.GetRequiredKeyedService<IChatClient>(provider.Key);

      try
      {
        ChatResponse response = await client.GetResponseAsync(messages, options, cancellationToken);
        response.AdditionalProperties ??= [];
        response.AdditionalProperties[SelectionKey] = new FallbackSelection(
          provider.Name, provider.Location, index > 0);
        Log.Information("[ANSWER] {Provider} / {Location}; fallback={Fallback}",
          provider.Name, provider.Location, index > 0);
        route.Add($"{provider.Name} [ANSWER]");
        Log.Information("[FALLBACK ROUTE] {Route:l}", string.Join(" --> ", route));
        return response;
      }
      // Advance only for classified provider unavailability, never caller cancellation or application errors.
      catch (Exception exception) when (
        !cancellationToken.IsCancellationRequested && IsUnavailable(exception))
      {
        Log.Warning("[PROVIDER {ProviderNumber}] {Provider}: UNAVAILABLE; trying next provider",
          index + 1, provider.Name);
        route.Add($"{provider.Name} [FAILED]");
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
