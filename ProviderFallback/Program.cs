using Microsoft.Extensions.AI;
using Microsoft.ML.OnnxRuntimeGenAI;
using OllamaSharp;
using OpenAI;
using ProviderFallback;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

// OpenAI client
builder.Services.AddKeyedChatClient("INTERNET", services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  OpenAIClient openAIClient = new(configuration["OpenAI:ApiKey"]!);
  var client = openAIClient.GetChatClient(configuration["OpenAI:ModelId"]!).AsIChatClient();

  return client;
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
  var client = new OnnxRuntimeGenAIChatClient(configuration["Onnx:ModelPath"]!);

  return client;
});

// Fallback chat client
builder.Services.AddChatClient(services => new FallbackChatClient(services));

builder.Services.AddOpenApi();

WebApplication app = builder.Build();
app.MapOpenApi();
app.MapScalarApiReference();

app.MapPost("/chat", async Task<IResult> (
  ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken,
  FallbackScenario scenario = FallbackScenario.Normal) =>
{
  Console.WriteLine("---");

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(
      [new(ChatRole.User, request.Message)],
      new FallbackChatOptions { Scenario = scenario },
      cancellationToken);

    return TypedResults.Ok(new
    {
      answer = response.Text
    });
  }
  catch (NoProviderAvailableException)
  {
    return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "No provider is available.",
      detail: "The internet, local-network, and in-process providers were unavailable. No static answer was substituted.");
  }
})
  .WithName("PortableChat")
  .WithSummary("Chat through internet, local-network, and in-process providers with simulated outages")
  .Produces(StatusCodes.Status200OK)
  .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

app.Run();
