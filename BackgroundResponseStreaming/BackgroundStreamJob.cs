using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Serilog;

namespace BackgroundResponseStreaming;

public sealed class BackgroundStreamJob
{
  private ResponseContinuationToken? continuationToken;
  private string savedText = string.Empty;

  public bool IsCompleted { get; private set; }

  public async Task SaveAsync(
    IChatClient chatClient,
    string message,
    CancellationToken cancellationToken)
  {
    await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync(
      [new(ChatRole.User, message)],
      new() { AllowBackgroundResponses = true },
      cancellationToken))
    {
      savedText += update.Text;

      if (update.ContinuationToken is not null)
      {
        continuationToken = update.ContinuationToken;
        Log.Information("[BACKGROUND] CONTINUATION TOKEN SAVED — provider response continues in background");
        return;
      }

      if (update.FinishReason == ChatFinishReason.Stop)
      {
        IsCompleted = true;
        return;
      }
    }

    throw new InvalidOperationException(
      "The provider did not return a continuation token or a completed response.");
  }

  public async IAsyncEnumerable<SseItem<string>> StreamAsync(
    IChatClient chatClient,
    [EnumeratorCancellation] CancellationToken cancellationToken)
  {
    yield return new SseItem<string>(savedText, "snapshot");

    if (!IsCompleted)
    {
      Log.Information("[BACKGROUND] RESUME DELIVERY FROM CONTINUATION TOKEN");
      string receivedText = savedText;
      bool providerCompleted = false;

      await foreach (ChatResponseUpdate update in ProviderBackgroundStream.ResumeAsync(
        chatClient, continuationToken, cancellationToken))
      {
        receivedText += update.Text;

        if (update.ContinuationToken is not null)
        {
          string delta = receivedText[savedText.Length..];
          savedText = receivedText;
          continuationToken = update.ContinuationToken;

          if (delta.Length > 0)
          {
            yield return new SseItem<string>(delta);
          }
        }

        if (update.FinishReason == ChatFinishReason.Stop)
        {
          providerCompleted = true;
        }
      }

      if (cancellationToken.IsCancellationRequested)
      {
        yield break;
      }

      if (!providerCompleted)
      {
        throw new InvalidOperationException(
          "The background stream ended without confirmed completion. Its last continuation token is retained.");
      }

      string finalDelta = receivedText[savedText.Length..];
      savedText = receivedText;
      continuationToken = null;
      IsCompleted = true;

      if (finalDelta.Length > 0)
      {
        yield return new SseItem<string>(finalDelta);
      }
    }

    Log.Information("[BACKGROUND] PROVIDER RESPONSE COMPLETED — final SSE event delivered");
    yield return new SseItem<string>(string.Empty, "completed");
  }
}
