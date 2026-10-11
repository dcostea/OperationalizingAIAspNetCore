using Microsoft.Extensions.AI;
using Microsoft.ML.OnnxRuntimeGenAI;
using OllamaSharp;
using OpenAI;
using ProviderFallback;
using Scalar.AspNetCore;
using Serilog;

#pragma warning disable OPENAI001 // The OpenAI Responses adapter is experimental.

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

// OpenAI client
builder.Services.AddKeyedChatClient("INTERNET", services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  OpenAIClient client = new(configuration["OpenAI:ApiKey"]!);
  return client.GetResponsesClient().AsIChatClient(configuration["OpenAI:ModelId"]!);
});

// Ollama client
builder.Services.AddKeyedChatClient("LAN", services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  OllamaApiClient client = new(new Uri(configuration["Ollama:Endpoint"]!),
    configuration["Ollama:ModelId"]!);
  return client;
});

// ONNX client
builder.Services.AddKeyedChatClient("IN_PROCESS", services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  return new OnnxRuntimeGenAIChatClient(configuration["Onnx:ModelPath"]!);
});

// The endpoint receives one IChatClient contract; the composite owns provider/location selection.
builder.Services.AddChatClient(services => new FallbackChatClient(services));

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

WebApplication app = builder.Build();
app.MapOpenApi();
app.MapScalarApiReference();
app.UseSerilogRequestLogging();
app.UseExceptionHandler();

app.MapPost("/chat", async Task<IResult> (
  ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken,
  FallbackStage scenario = FallbackStage.Normal) =>
{
  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(
      [new(ChatRole.User, request.Message)],
      new FallbackChatOptions { MaxOutputTokens = 256, Scenario = scenario },
      cancellationToken);
    FallbackSelection selection = FallbackChatClient.GetSelection(response);

    return TypedResults.Ok(new
    {
      answer = response.Text,
      provider = selection.Provider,
      location = selection.Location,
      fallbackUsed = selection.FallbackUsed
    });
  }
  catch (NoProviderAvailableException)
  {
    return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "No provider is available.",
      detail: "The internet, local-network, and in-process stages were unavailable. No static answer was substituted.");
  }
})
  .WithName("PortableChat")
  .WithSummary("Chat through internet, local-network, and in-process providers with simulated outages")
  .Produces(StatusCodes.Status200OK)
  .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
  .ProducesProblem(StatusCodes.Status500InternalServerError);

app.Run();

namespace ProviderFallback
{
  public partial class Program;
}
