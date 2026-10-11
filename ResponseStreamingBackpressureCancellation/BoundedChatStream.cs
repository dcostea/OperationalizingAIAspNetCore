using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.AI;
using Serilog;

namespace ResponseStreamingBackpressureCancellation;

public static class BoundedChatStream
{
  public static async IAsyncEnumerable<SseItem<string>> StreamAsync(
    IChatClient chatClient,
    string message,
    bool slowConsumer,
    StreamingOptions options,
    [EnumeratorCancellation] CancellationToken cancellationToken = default)
  {
    // Bound queued chunks so a slow consumer pauses the provider producer instead of growing memory.
    Channel<string> channel = Channel.CreateBounded<string>(new BoundedChannelOptions(options.ChannelCapacity)
    {
      FullMode = BoundedChannelFullMode.Wait,
      SingleReader = true,
      SingleWriter = true
    });

    // Stopping the SSE consumer must also stop the provider producer.
    using CancellationTokenSource stopProducer =
      CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    using CancellationTokenRegistration cancellationRegistration = cancellationToken.Register(() =>
      Log.Information("[STREAM] CANCEL REQUESTED — request aborted"));

    // Producer: read provider updates and write them into the bounded channel.
    Task producerTask = ProduceToChannelAsync(
      chatClient, message, channel, options.ChannelCapacity, stopProducer.Token);

    // Consumer: read channel items and send them to the browser as SSE events.
    int chunksSent = 0;
    try
    {
      await foreach (string chunk in channel.Reader.ReadAllAsync(cancellationToken))
      {
        Log.Information("[CHANNEL READ]  {Occupancy:l}",
          ChannelOccupancy(channel.Reader, options.ChannelCapacity));

        if (slowConsumer)
        {
          await Task.Delay(options.SlowConsumerDelayMs, cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (cancellationToken.IsCancellationRequested) yield break;

        chunksSent++;

        yield return new SseItem<string>(chunk);
      }

      if (cancellationToken.IsCancellationRequested) yield break;

      Log.Information("[STREAM] COMPLETED — {Chunks} chunks", chunksSent);
      yield return new SseItem<string>(string.Empty, eventType: "completed");
    }
    finally
    {
      // Stop early production, then wait for its cleanup before ending the request.
      await stopProducer.CancelAsync();
      await producerTask;

      if (cancellationToken.IsCancellationRequested)
      {
        Log.Information("[STREAM] CANCELLED — producer stopped; {Chunks} chunks sent", chunksSent);
      }
    }
  }

  private static async Task ProduceToChannelAsync(
    IChatClient chatClient,
    string message,
    Channel<string> channel,
    int channelCapacity,
    CancellationToken cancellationToken)
  {
    int waitNumber = 0;
    try
    {
      await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync(
        [new(ChatRole.User, message)], cancellationToken: cancellationToken))
      {
        if (string.IsNullOrEmpty(update.Text)) continue;

        if (channel.Writer.TryWrite(update.Text))
        {
          Log.Information("[CHANNEL WRITE] {Occupancy:l}",
            ChannelOccupancy(channel.Reader, channelCapacity));
          continue;
        }

        waitNumber++;
        Log.Information("[BACKPRESSURE wait #{Wait}] PAUSED {Occupancy:l}",
          waitNumber, ChannelOccupancy(channel.Reader, channelCapacity));

        // Waiting here is backpressure: provider enumeration cannot advance until capacity is free.
        await channel.Writer.WriteAsync(update.Text, cancellationToken);

        Log.Information("[BACKPRESSURE wait #{Wait}] RESUMED {Occupancy:l} — waiting chunk entered",
          waitNumber, ChannelOccupancy(channel.Reader, channelCapacity));
      }

      channel.Writer.TryComplete();
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      channel.Writer.TryComplete();
    }
    catch (Exception exception)
    {
      channel.Writer.TryComplete(exception);
    }
  }

  private static string ChannelOccupancy(ChannelReader<string> reader, int capacity)
  {
    int used = reader.Count;
    return $"[{new string('█', used)}{new string('░', capacity - used)}] {used}/{capacity}";
  }
}
