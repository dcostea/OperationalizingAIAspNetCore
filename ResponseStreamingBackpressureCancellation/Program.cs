using System.Net.ServerSentEvents;
using ResponseStreamingBackpressureCancellation;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;
using Serilog.Events;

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
app.Use(async (httpContext, next) =>
{
  bool isStreamRequest = httpContext.Request.Path.StartsWithSegments("/stream");

  try
  {
    await next(httpContext);
  }
  finally
  {
    if (isStreamRequest)
    {
      Console.WriteLine("---");
    }
  }
});
app.UseSerilogRequestLogging(options =>
{
  options.MessageTemplate =
    "[HTTP RESPONSE] {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0} ms";
  options.GetLevel = (httpContext, _, _) =>
    httpContext.Request.Path.StartsWithSegments("/stream")
      ? LogEventLevel.Information
      : LogEventLevel.Verbose;
});

app.MapGet("/stream", (
  string message,
  string provider,
  IServiceProvider services,
  CancellationToken cancellationToken,
  bool slowConsumer = false) =>
{
  IChatClient chatClient = services.GetRequiredKeyedService<IChatClient>(provider);
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  StreamingOptions options = configuration.GetSection("StreamingOptions").Get<StreamingOptions>()!;
  Log.Information("[HTTP REQUEST] STREAM — {Provider}; slowConsumer={SlowConsumer}; capacity={Capacity}; delay={DelayMs}ms",
    provider, slowConsumer, options.ChannelCapacity, options.SlowConsumerDelayMs);

  // Slow only server-side consumption so channel saturation and producer waits are visible.
  return TypedResults.ServerSentEvents(BoundedChatStream.StreamAsync(
    chatClient, message, slowConsumer, options, cancellationToken));
})
  .Produces<SseItem<string>>(StatusCodes.Status200OK, "text/event-stream")
  .WithName("Stream")
  .WithSummary("Stream AI text through a bounded channel with backpressure and cancellation");

app.Run();

namespace ResponseStreamingBackpressureCancellation
{
  public partial class Program;
}
