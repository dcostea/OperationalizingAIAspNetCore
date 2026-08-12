using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;
using ControlledResponseStreaming;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClientOptions section is missing.");

  return new FakeChatClient(options);
});

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  return configuration.GetSection("StreamingControlOptions").Get<StreamingControlOptions>() ?? new StreamingControlOptions();
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();
int httpRequestCount = 0;

// Streams the fake provider's response over SSE with three operational controls:
// 1. linked cancellation: client disconnect OR the configured max stream duration;
// 2. a bounded channel between the provider (producer) and the SSE writer (consumer),
//    so a slow consumer applies backpressure instead of growing an unbounded buffer;
// 3. structured logs for first-token latency, total duration, update count, and outcome.
app.MapGet("/stream", (
  string message,
  bool slowConsumer,
  FakeChatClient chatClient,
  StreamingControlOptions options,
  HttpContext httpContext) =>
{
  int httpRequestId = Interlocked.Increment(ref httpRequestCount);
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST #{HttpRequestId}] [STREAM] {Prompt}", httpRequestId, message);

  async IAsyncEnumerable<string> StreamControlledAsync([EnumeratorCancellation] CancellationToken enumeratorToken)
  {
    using CancellationTokenSource deadlineSource = new(options.MaxStreamDuration);
    using CancellationTokenSource linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
      enumeratorToken,
      httpContext.RequestAborted,
      deadlineSource.Token);

    Channel<string> channel = Channel.CreateBounded<string>(new BoundedChannelOptions(options.ChannelCapacity)
    {
      FullMode = BoundedChannelFullMode.Wait,
      SingleReader = true,
      SingleWriter = true
    });

    Stopwatch stopwatch = Stopwatch.StartNew();
    long firstUpdateMs = -1;
    int updateCount = 0;
    bool completed = false;

    async Task ProduceAsync()
    {
      try
      {
        await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync(
          [new(ChatRole.User, message)], cancellationToken: linkedSource.Token))
        {
          if (!string.IsNullOrEmpty(update.Text))
          {
            if (!channel.Writer.TryWrite(update.Text))
            {
              Log.Information("[STREAM #{HttpRequestId}] Channel full — producer waiting for consumer capacity", httpRequestId);
              await channel.Writer.WriteAsync(update.Text, linkedSource.Token);
            }
          }
        }
      }
      catch (Exception exception)
      {
        channel.Writer.TryComplete(exception);
        return;
      }

      channel.Writer.TryComplete();
    }

    Task producer = ProduceAsync();

    try
    {
      await foreach (string chunk in channel.Reader.ReadAllAsync(linkedSource.Token))
      {
        if (firstUpdateMs < 0)
        {
          firstUpdateMs = stopwatch.ElapsedMilliseconds;
          Log.Information("[STREAM #{HttpRequestId}] First provider update received after {FirstUpdateMs} ms", httpRequestId, firstUpdateMs);
        }

        updateCount++;

        if (slowConsumer && options.SlowConsumerDelayMs > 0)
        {
          await Task.Delay(options.SlowConsumerDelayMs, linkedSource.Token);
        }

        yield return chunk;
      }

      await producer;
      completed = true;
    }
    finally
    {
      if (!completed)
      {
        await linkedSource.CancelAsync();
        channel.Writer.TryComplete();
        try
        {
          await producer;
        }
        catch (OperationCanceledException) when (linkedSource.IsCancellationRequested)
        {
        }
      }

      if (completed)
      {
        Log.Information(
          "[STREAM #{HttpRequestId}] Completed — {UpdateCount} updates, first provider update {FirstUpdateMs} ms, total {TotalMs} ms",
          httpRequestId, updateCount, firstUpdateMs, stopwatch.ElapsedMilliseconds);
      }
      else
      {
        string cancellationSource = deadlineSource.IsCancellationRequested
          ? "max stream duration exceeded"
          : httpContext.RequestAborted.IsCancellationRequested
            ? "client disconnected"
            : "enumeration aborted";

        Log.Warning(
          "[STREAM #{HttpRequestId}] Canceled ({CancellationSource}) — partial response, {UpdateCount} updates emitted, first provider update {FirstUpdateMs} ms, total {TotalMs} ms",
          httpRequestId, cancellationSource, updateCount, firstUpdateMs, stopwatch.ElapsedMilliseconds);
      }
    }
  }

  return TypedResults.ServerSentEvents(StreamControlledAsync(httpContext.RequestAborted));
})
  .WithName("Stream")
  .WithSummary("Stream a response with linked cancellation, a stream deadline, and bounded backpressure.");

app.MapGet("/stats", (FakeChatClient fakeChatClient) =>
    Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithSummary("Provider call statistics.");

app.Run();
