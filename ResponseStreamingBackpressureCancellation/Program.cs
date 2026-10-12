using System.Net.ServerSentEvents;
using ResponseStreamingBackpressureCancellation;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using OpenAI;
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

app.MapGet("/stream", (
  string message,
  string provider,
  IServiceProvider services,
  CancellationToken cancellationToken,
  bool slowConsumer = false) =>
{
  Console.WriteLine("---");
  IChatClient chatClient = services.GetRequiredKeyedService<IChatClient>(provider);
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  StreamingOptions options = configuration.GetSection("StreamingOptions").Get<StreamingOptions>()!;
  Log.Information("[HTTP REQUEST] STREAM — {Provider}; slowConsumer={SlowConsumer}; capacity={Capacity}; delay={DelayMs}ms",
    provider, slowConsumer, options.ChannelCapacity, options.SlowConsumerDelayMs);

  // Slow only server-side consumption so channel saturation and producer waits are visible.
  var response = TypedResults.ServerSentEvents(BoundedChatStream.StreamAsync(
    chatClient, message, slowConsumer, options, cancellationToken));

  Log.Information("[HTTP RESPONSE] STREAM — 200 OK — SSE started");
  return response;
})
  .Produces<SseItem<string>>(StatusCodes.Status200OK, "text/event-stream")
  .WithName("Stream")
  .WithSummary("Stream AI text through a bounded channel with backpressure and cancellation");

app.Run();

namespace ResponseStreamingBackpressureCancellation
{
  public partial class Program;
}
