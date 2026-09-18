using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

string model = builder.Configuration["OpenAI:ModelId"]!;
string apiKey = builder.Configuration["OpenAI:ApiKey"]!;

builder.Services.AddChatClient(_ => new OpenAIClient(apiKey)
  .GetChatClient(model)
  .AsIChatClient());

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/stream", (
  string message,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  async IAsyncEnumerable<SseItem<string>> StreamTextAsync([EnumeratorCancellation] CancellationToken ct)
  {
    await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync(
      [new(ChatRole.User, message)], cancellationToken: ct))
    {
      if (!string.IsNullOrEmpty(update.Text))
      {
        yield return new SseItem<string>(update.Text);
      }
    }

    ct.ThrowIfCancellationRequested();
    yield return new SseItem<string>(string.Empty, eventType: "completed");
  }

  return TypedResults.ServerSentEvents(StreamTextAsync(cancellationToken));
});

Log.Information("[CHAT CLIENT: OpenAI]");

app.Run();
