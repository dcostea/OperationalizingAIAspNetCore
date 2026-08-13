using Microsoft.Extensions.AI;
using OllamaSharp;
using OpenAI;

namespace ProviderAgnosticFallback;

internal static class ProviderClients
{
  public static IChatClient CreateOpenAI(IConfiguration configuration)
  {
    string model = GetRequired(configuration, "AI:OpenAI:ModelId");
    string apiKey = GetRequired(configuration, "AI:OpenAI:ApiKey");

    return new OpenAIClient(apiKey)
      .GetChatClient(model)
      .AsIChatClient();
  }

  public static IChatClient CreateOllama(IConfiguration configuration)
  {
    string endpoint = GetRequired(configuration, "AI:Ollama:Endpoint");
    string model = GetRequired(configuration, "AI:Ollama:ModelId");

    return new OllamaApiClient(new Uri(endpoint), model);
  }

  private static string GetRequired(IConfiguration configuration, string key) =>
    configuration[key] ?? throw new InvalidOperationException($"{key} configuration is missing.");
}
