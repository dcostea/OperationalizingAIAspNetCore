using System.ClientModel;
using System.Net;
using Microsoft.Extensions.AI;
using Serilog;

namespace ProviderFallback;

public sealed class FallbackChatClient(IServiceProvider services) : IChatClient
{
  private static readonly ProviderCandidate[] Providers =
  [
    new("INTERNET", "OpenAI"),
    new("LAN", "Ollama"),
    new("IN_PROCESS", "ONNX")
  ];

  public async Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    FallbackScenario scenario = (options as FallbackChatOptions)?.Scenario ?? FallbackScenario.Normal;

    Log.Information("[FALLBACK] Scenario: {Scenario}", scenario);

    for (int index = 0; index < Providers.Length; index++)
    {
      cancellationToken.ThrowIfCancellationRequested();
      ProviderCandidate provider = Providers[index];
      if ((int)scenario > index)
      {
        // Simulate provider failure without resolving or calling the skipped provider.
        Log.Information("[PROVIDER {ProviderNumber}] {Provider}: UNAVAILABLE",
          index + 1, provider.Name);
        continue;
      }

      Log.Information("[PROVIDER {ProviderNumber}] {Provider}: AVAILABLE",
        index + 1, provider.Name);

      // Resolve the provider and call it. If it fails, log and continue to the next provider.
      IChatClient client = services.GetRequiredKeyedService<IChatClient>(provider.Key);

      try
      {
        ChatResponse response = await client.GetResponseAsync(messages, options, cancellationToken);
        Log.Information("[ANSWER] {Provider}; fallback={Fallback}",
          provider.Name, index > 0);
        return response;
      }
      // If the provider fails, log and continue to the next provider.
      catch (Exception exception) when (
        !cancellationToken.IsCancellationRequested && IsUnavailable(exception))
      {
        Log.Warning("[PROVIDER {ProviderNumber}] {Provider}: UNAVAILABLE; trying next provider",
          index + 1, provider.Name);
      }
    }

    throw new NoProviderAvailableException();
  }

  IAsyncEnumerable<ChatResponseUpdate> IChatClient.GetStreamingResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    CancellationToken cancellationToken) =>
    throw new NotSupportedException("This sample demonstrates non-streaming provider fallback.");

  object? IChatClient.GetService(Type serviceType, object? serviceKey) =>
    serviceType == typeof(FallbackChatClient) ? this : null;

  void IDisposable.Dispose() { }

  // Determine if the exception indicates that the provider is unavailable.
  private static bool IsUnavailable(Exception exception) =>
    exception switch
    {
      ClientResultException openAi =>
        openAi.Status <= 0 || openAi.Status == 408 || openAi.Status >= 500,
      HttpRequestException http =>
        http.StatusCode is null or HttpStatusCode.RequestTimeout || (int)http.StatusCode >= 500,
      TimeoutException or OperationCanceledException => true,
      _ => false
    };
}
