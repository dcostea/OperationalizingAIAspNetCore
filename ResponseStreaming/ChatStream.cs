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
    // Forward each provider update directly to the browser as an SSE event.
    int chunksSent = 0;
    await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync(
      [new(ChatRole.User, message)], cancellationToken: cancellationToken))
    {
      if (string.IsNullOrEmpty(update.Text)) continue;

      chunksSent++;
      yield return new SseItem<string>(update.Text);
    }

    cancellationToken.ThrowIfCancellationRequested();

    Log.Information("[STREAM] COMPLETED — {Chunks} chunks", chunksSent);
    yield return new SseItem<string>(string.Empty, eventType: "completed");
  }
}
