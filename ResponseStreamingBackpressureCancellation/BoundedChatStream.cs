using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.AI;

namespace ResponseStreamingBackpressureCancellation;

public static class BoundedChatStream
{
  public static async IAsyncEnumerable<SseItem<string>> StreamAsync(
    IChatClient chatClient,
    string message,
    bool slowConsumer,
    StreamingOptions options,
    ILogger logger,
    int requestId,
    [EnumeratorCancellation] CancellationToken cancellationToken = default)
  {
    // Disposing the SSE stream must also stop the producer.
    using CancellationTokenSource producerCancellation =
      CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    using CancellationTokenRegistration cancellationRegistration = cancellationToken.Register(() =>
      logger.LogInformation("[STREAM #{RequestId}] CANCEL REQUESTED — request aborted", requestId));
    Channel<string> channel = Channel.CreateBounded<string>(new BoundedChannelOptions(options.ChannelCapacity)
    {
      FullMode = BoundedChannelFullMode.Wait,
      SingleReader = true,
      SingleWriter = true
    });

    Task producer = ProduceAsync();
    int chunks = 0;
    try
    {
      await foreach (string chunk in channel.Reader.ReadAllAsync())
      {
        logger.LogInformation("[CHANNEL request #{RequestId}] READ  {Occupancy}",
          requestId, Occupancy());
        if (slowConsumer)
        {
          await Task.Delay(options.SlowConsumerDelayMs, cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (cancellationToken.IsCancellationRequested) yield break;

        chunks++;
        yield return new SseItem<string>(chunk);
      }

      if (cancellationToken.IsCancellationRequested) yield break;

      logger.LogInformation("[STREAM #{RequestId}] COMPLETED — {Chunks} chunks", requestId, chunks);
      yield return new SseItem<string>(string.Empty, eventType: "completed");
    }
    finally
    {
      await producerCancellation.CancelAsync();
      await producer;

      if (cancellationToken.IsCancellationRequested)
      {
        logger.LogInformation("[STREAM #{RequestId}] CANCELLED — producer stopped; {Chunks} chunks sent",
          requestId, chunks);
      }
    }

    async Task ProduceAsync()
    {
      int backpressureWait = 0;
      try
      {
        await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync(
          [new(ChatRole.User, message)], cancellationToken: producerCancellation.Token))
        {
          if (string.IsNullOrEmpty(update.Text)) continue;
          if (channel.Writer.TryWrite(update.Text))
          {
            logger.LogInformation("[CHANNEL request #{RequestId}] WRITE {Occupancy}",
              requestId, Occupancy());
            continue;
          }

          backpressureWait++;
          logger.LogInformation(
            "[BACKPRESSURE request #{RequestId}, wait #{Wait}] PAUSED {Occupancy}",
            requestId, backpressureWait, Occupancy());
          await channel.Writer.WriteAsync(update.Text, producerCancellation.Token);
          logger.LogInformation(
            "[BACKPRESSURE request #{RequestId}, wait #{Wait}] RESUMED {Occupancy} — waiting chunk entered",
            requestId, backpressureWait, Occupancy());
        }

        channel.Writer.TryComplete();
      }
      catch (OperationCanceledException) when (producerCancellation.IsCancellationRequested)
      {
        channel.Writer.TryComplete();
      }
      catch (Exception exception)
      {
        channel.Writer.TryComplete(exception);
      }
    }

    string Occupancy()
    {
      int used = channel.Reader.Count;
      return $"[{new string('█', used)}{new string('░', options.ChannelCapacity - used)}] "
        + $"{used}/{options.ChannelCapacity}";
    }
  }
}
