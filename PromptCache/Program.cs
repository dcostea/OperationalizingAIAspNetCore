using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

// OpenAIClient
builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  var client = new OpenAIClient(configuration["OpenAI:ApiKey"])
    .GetChatClient(configuration["OpenAI:ModelId"])
    .AsIChatClient();

  return client;
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapOpenApi();
app.MapScalarApiReference();

string systemPrompt = await File.ReadAllTextAsync(
  Path.Combine(AppContext.BaseDirectory, "SystemPrompt.md"));

int httpRequestCount = 0;

app.MapPost("/chat", async (
  ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  int httpRequestId = Interlocked.Increment(ref httpRequestCount);
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST #{HttpRequestId}] {Question}", httpRequestId, request.Message);

  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.System, systemPrompt), new(ChatRole.User, request.Message)],
    cancellationToken: cancellationToken);

  string cacheOutcome = response.Usage?.CachedInputTokenCount > 0 ? "HIT" : "NO CACHED TOKENS";

  Log.Information(
    "[PROMPT CACHE] {CacheOutcome} — provider called; input {InputTokens}, cached input {CachedInputTokens}, output {OutputTokens}, total {TotalTokens} tokens.",
    cacheOutcome,
    response.Usage?.InputTokenCount,
    response.Usage?.CachedInputTokenCount,
    response.Usage?.OutputTokenCount,
    response.Usage?.TotalTokenCount);
  Log.Information("[HTTP RESPONSE #{HttpRequestId}] [200 OK]", httpRequestId);

  return Results.Ok(new
  {
    answer = response.Text,
    input_tokens = response.Usage?.InputTokenCount,
    cached_input_tokens = response.Usage?.CachedInputTokenCount,
    output_tokens = response.Usage?.OutputTokenCount,
    total_tokens = response.Usage?.TotalTokenCount
  });
})
  .WithName("Chat")
  .WithDescription("Calls OpenAI with the same long course prompt and reports provider token usage. Change only the final question, then look for cached_input_tokens greater than zero.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

Log.Information("[CHAT CLIENT: OpenAI]");
Log.Information("[PROMPT CACHE: provider-managed; enabled automatically for supported models]");

app.Run();
