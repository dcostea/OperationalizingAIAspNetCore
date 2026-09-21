using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using ProviderAgnosticFallback;
using Scalar.AspNetCore;
using Serilog;
using ResiliencyMiddleware;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

builder.Services.AddKeyedChatClient("OPENAI", services =>
  ProviderClients.CreateOpenAI(services.GetRequiredService<IConfiguration>()));
builder.Services.AddKeyedChatClient("OLLAMA", services =>
  ProviderClients.CreateOllama(services.GetRequiredService<IConfiguration>()));
builder.Services.AddKeyedChatClient("PRIMARY", services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  IChatClient openAiClient = services.GetRequiredKeyedService<IChatClient>("OPENAI");
  IChatClient ollamaClient = services.GetRequiredKeyedService<IChatClient>("OLLAMA");
  bool forcePrimaryFailure = configuration.GetValue("Demo:ForcePrimaryFailure", false);
  string degradedMessage = configuration["AI:DegradedMessage"]
    ?? "The AI providers are temporarily unavailable.";
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  IChatClient primaryClient = forcePrimaryFailure
    ? new TransientFailureChatClient()
    : openAiClient;

  return primaryClient
    .AsBuilder()
      .UseFallback(ollamaClient, degradedMessage, loggerFactory.CreateLogger("ProviderFallback"))
    .Build();
});

builder.Services.AddOpenApi();

WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  [FromBody] ChatDomain.ChatRequest request,
  [FromKeyedServices("PRIMARY")] IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  ChatResponse response = await chatClient.GetResponseAsync(
    [new ChatMessage(ChatRole.User, request.Message)],
    cancellationToken: cancellationToken);

  string provider = response.Text.StartsWith("[FALLBACK: TIER 2]", StringComparison.Ordinal)
    ? "Ollama"
    : response.Text.StartsWith("[FALLBACK: TIER 3]", StringComparison.Ordinal)
      ? "Static"
      : response.Text.StartsWith("[FALLBACK: TIER 1]", StringComparison.Ordinal)
        ? "Cache"
        : "OpenAI";

  return Results.Ok(new { answer = response.Text, provider });
})
  .WithName("ProviderAgnosticFallbackChat")
  .WithDescription("Returns a response from the primary chat client, falling back to secondary clients if necessary.");

Log.Information("[PRIMARY CHAT CLIENT: OpenAI] [SECONDARY CHAT CLIENT: Ollama]");

app.Run();

namespace ProviderAgnosticFallback
{
  public partial class Program;
}
