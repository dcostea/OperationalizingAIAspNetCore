using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Microsoft.ML.OnnxRuntimeGenAI;
using OllamaSharp;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));
builder.Services.AddChatClient(services => CreateChatClient(
  services.GetRequiredService<IConfiguration>()));
builder.Services.AddOpenApi();

WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  [FromBody] ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.User, request.Message)],
    cancellationToken: cancellationToken);

  return Results.Ok(new
  {
    answer = response.Text,
    finish_reason = response.FinishReason
  });
})
  .WithName("Chat")
  .WithSummary("Send a prompt through the configured IChatClient provider.");

Log.Information("[AI PROVIDER: {Provider}]", builder.Configuration["AI:Provider"]);

app.Run();

static IChatClient CreateChatClient(IConfiguration configuration)
{
  string provider = configuration["AI:Provider"]
    ?? throw new InvalidOperationException("AI:Provider configuration is missing.");

  return provider.ToUpperInvariant() switch
  {
    "OPENAI" => CreateOpenAIChatClient(configuration),
    "OLLAMA" => CreateOllamaChatClient(configuration),
    "ONNX" => CreateOnnxChatClient(configuration),
    _ => throw new InvalidOperationException(
      $"AI:Provider '{provider}' is not supported. Use OpenAI, Ollama, or Onnx.")
  };
}

static IChatClient CreateOpenAIChatClient(IConfiguration configuration)
{
  string model = GetRequiredConfiguration(configuration, "AI:OpenAI:ModelId");
  string apiKey = GetRequiredConfiguration(configuration, "AI:OpenAI:ApiKey");

  return new OpenAIClient(apiKey)
    .GetChatClient(model)
    .AsIChatClient();
}

static IChatClient CreateOllamaChatClient(IConfiguration configuration)
{
  string endpoint = GetRequiredConfiguration(configuration, "AI:Ollama:Endpoint");
  string model = GetRequiredConfiguration(configuration, "AI:Ollama:ModelId");

  return new OllamaApiClient(new Uri(endpoint), model);
}

static IChatClient CreateOnnxChatClient(IConfiguration configuration)
{
  string modelPath = GetRequiredConfiguration(configuration, "AI:Onnx:ModelPath");
  Config config = new(modelPath);
  Model model = new(config);

  return new OnnxRuntimeGenAIChatClient(model);
}

static string GetRequiredConfiguration(IConfiguration configuration, string key) =>
  configuration[key] ?? throw new InvalidOperationException($"{key} configuration is missing.");

namespace ProviderAgnosticChat
{
  public partial class Program;
}
