using Microsoft.Extensions.AI;
using Microsoft.ML.OnnxRuntimeGenAI;
using OllamaSharp;
using OpenAI;

namespace ProviderAgnosticChat;

internal static class ChatClientFactory
{
  public static IChatClient Create(IConfiguration configuration)
  {
    string provider = GetRequired(configuration, "AI:Provider");

    return provider.ToUpperInvariant() switch
    {
      "OPENAI" => CreateOpenAI(configuration),
      "OLLAMA" => CreateOllama(configuration),
      "ONNX" => CreateOnnx(configuration),
      _ => throw new InvalidOperationException(
        $"AI:Provider '{provider}' is not supported. Use OpenAI, Ollama, or Onnx.")
    };
  }

  public static string GetLabel(IConfiguration configuration) =>
    GetRequired(configuration, "AI:Provider").ToUpperInvariant() switch
    {
      "OPENAI" => "OpenAI",
      "OLLAMA" => "Ollama",
      "ONNX" => "ONNX Runtime GenAI",
      string provider => throw new InvalidOperationException(
        $"AI:Provider '{provider}' is not supported. Use OpenAI, Ollama, or Onnx.")
    };

  private static IChatClient CreateOpenAI(IConfiguration configuration)
  {
    string model = GetRequired(configuration, "AI:OpenAI:ModelId");
    string apiKey = GetRequired(configuration, "AI:OpenAI:ApiKey");

    return new OpenAIClient(apiKey)
      .GetChatClient(model)
      .AsIChatClient();
  }

  private static IChatClient CreateOllama(IConfiguration configuration)
  {
    string endpoint = GetRequired(configuration, "AI:Ollama:Endpoint");
    string model = GetRequired(configuration, "AI:Ollama:ModelId");

    return new OllamaApiClient(new Uri(endpoint), model);
  }

  private static IChatClient CreateOnnx(IConfiguration configuration)
  {
    string modelPath = GetRequired(configuration, "AI:Onnx:ModelPath");
    Config config = new(modelPath);
    Model model = new(config);

    return new OnnxRuntimeGenAIChatClient(model);
  }

  private static string GetRequired(IConfiguration configuration, string key) =>
    configuration[key] ?? throw new InvalidOperationException($"{key} configuration is missing.");
}
