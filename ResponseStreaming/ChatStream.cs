using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Serilog;

namespace ResponseStreaming;

public static class ChatStream
{
  public static async IAsyncEnumerable<SseItem<string>> StreamAsync(
    IChatClient chatClient,
    string message,
    [EnumeratorCancellation] CancellationToken cancellationToken)
  {
    // Forward each provider update immediately: no full-answer buffer or application queue.
    int chunksSent = 0;
    await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync(
      [new(ChatRole.User, message)], cancellationToken: cancellationToken))
    {
      if (string.IsNullOrEmpty(update.Text)) continue;

      chunksSent++;
      yield return new SseItem<string>(update.Text);
    }

    // Emit completed only after normal provider enumeration, never after cancellation or failure.
    cancellationToken.ThrowIfCancellationRequested();

    Log.Information("[STREAM] COMPLETED — {Chunks} chunks", chunksSent);
    yield return new SseItem<string>(string.Empty, eventType: "completed");
  }
}
