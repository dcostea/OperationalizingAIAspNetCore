using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddChatClient(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>()!;

  Log.Information("[CHAT CLIENT: FakeChatClient]");

  return new FakeChatClient(options);
});


builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.UseDefaultFiles();
app.UseStaticFiles();

// A bounded channel sits between the provider and the SSE writer. When the simulated consumer
// is slow and the channel fills, producer writes wait instead of growing an unbounded buffer.
app.MapGet("/stream", (
  string message,
  bool slowConsumer,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  const int ChannelCapacity = 4;
  const int SlowConsumerDelayMs = 500;

  async IAsyncEnumerable<SseItem<string>> StreamWithBackpressureAsync(
    [EnumeratorCancellation] CancellationToken enumeratorToken)
  {
    Channel<string> channel = Channel.CreateBounded<string>(new BoundedChannelOptions(ChannelCapacity)
    {
      FullMode = BoundedChannelFullMode.Wait,
      SingleReader = true,
      SingleWriter = true
    });

    async Task ProduceAsync()
    {
      try
      {
        await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync(
          [new(ChatRole.User, message)], cancellationToken: enumeratorToken))
        {
          if (!string.IsNullOrEmpty(update.Text))
          {
            if (!channel.Writer.TryWrite(update.Text))
            {
              Log.Information("[BACKPRESSURE] Channel full — producer waiting for consumer capacity");
              await channel.Writer.WriteAsync(update.Text, enumeratorToken);
            }
          }
        }
      }
      finally
      {
        channel.Writer.TryComplete();
      }
    }

    Task producer = ProduceAsync();

    await foreach (string chunk in channel.Reader.ReadAllAsync(enumeratorToken))
    {
      if (slowConsumer)
      {
        await Task.Delay(SlowConsumerDelayMs, enumeratorToken);
      }

      yield return new SseItem<string>(chunk);
    }

    await producer;
    enumeratorToken.ThrowIfCancellationRequested();
    yield return new SseItem<string>(string.Empty, eventType: "completed");
  }

  return TypedResults.ServerSentEvents(StreamWithBackpressureAsync(cancellationToken));
})
  .WithName("Stream")
  .WithDescription("Stream a response from the chat client with optional backpressure for slow consumers.");

app.Run();
