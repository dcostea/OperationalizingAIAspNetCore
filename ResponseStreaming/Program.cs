using System.Net.ServerSentEvents;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using OpenAI;
using ResponseStreaming;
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
  CancellationToken cancellationToken) =>
{
  IChatClient chatClient = services.GetRequiredKeyedService<IChatClient>(provider);
  Log.Information("[HTTP REQUEST] STREAM — {Provider}", provider);

  // Write the async provider updates as SSE; the request token follows browser disconnection.
  return TypedResults.ServerSentEvents(ChatStream.StreamAsync(
    chatClient, message, cancellationToken));
})
  .Produces<SseItem<string>>(StatusCodes.Status200OK, "text/event-stream")
  .WithName("Stream")
  .WithSummary("Stream AI text as SSE without buffering or an application queue");

app.Run();

namespace ResponseStreaming
{
  public partial class Program;
}
