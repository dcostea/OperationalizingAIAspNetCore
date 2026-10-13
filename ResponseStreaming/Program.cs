using System.Net.ServerSentEvents;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using OpenAI;
using ResponseStreaming;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

// FakeChatClient
builder.Services.AddKeyedChatClient("FAKE", services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions").Get<FakeChatClientOptions>()!;
  return new FakeChatClient(options);
});

// OpenAIClient
builder.Services.AddKeyedChatClient("OPENAI", services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  OpenAIClient client = new(configuration["OpenAI:ApiKey"]!);
  return client.GetChatClient(configuration["OpenAI:ModelId"]!).AsIChatClient();
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/non-stream", async (
  string message,
  string provider,
  IServiceProvider services,
  CancellationToken cancellationToken) =>
{
  Console.WriteLine("---");
  IChatClient chatClient = services.GetRequiredKeyedService<IChatClient>(provider);
  Log.Information("[HTTP REQUEST] NON-STREAM — {Provider}", provider);

  // Get the complete response from the AI model after generation finishes.
  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.User, message)], cancellationToken: cancellationToken);

  Log.Information("[HTTP RESPONSE] NON-STREAM — 200 OK");

  return TypedResults.Ok(new { answer = response.Text });
})
  .WithName("Response")
  .WithSummary("Return a complete AI response after generation finishes");

app.MapGet("/stream", (
  string message,
  string provider,
  IServiceProvider services,
  CancellationToken cancellationToken) =>
{
  Console.WriteLine("---");
  IChatClient chatClient = services.GetRequiredKeyedService<IChatClient>(provider);
  Log.Information("[HTTP REQUEST] STREAM — {Provider}", provider);

  // Write the async provider updates as SSE; the request token follows browser disconnection.
  var response = TypedResults.ServerSentEvents(ChatStream.StreamAsync(
    chatClient, message, cancellationToken));

  Log.Information("[HTTP RESPONSE] STREAM — 200 OK — SSE started");

  return response;
})
  .Produces<SseItem<string>>(StatusCodes.Status200OK, "text/event-stream")
  .WithName("Stream")
  .WithSummary("Stream AI text as SSE without buffering or an application queue");

app.Run();

namespace ResponseStreaming
{
  public partial class Program;
}
