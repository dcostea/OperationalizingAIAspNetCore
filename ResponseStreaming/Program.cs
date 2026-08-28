using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;
using System.Runtime.CompilerServices;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

string model = builder.Configuration["OpenAI:ModelId"]
  ?? throw new InvalidOperationException("OpenAI:ModelId configuration is missing.");
string apiKey = builder.Configuration["OpenAI:ApiKey"]
  ?? throw new InvalidOperationException("OpenAI:ApiKey configuration is missing.");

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
  async IAsyncEnumerable<string> StreamTextAsync([EnumeratorCancellation] CancellationToken ct)
  {
    await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync(
      [new(ChatRole.User, message)], cancellationToken: ct))
    {
      if (!string.IsNullOrEmpty(update.Text))
      {
        yield return update.Text;
      }
    }
  }

  return TypedResults.ServerSentEvents(StreamTextAsync(cancellationToken));
});

Log.Information("[CHAT CLIENT: OpenAI]");

app.Run();
