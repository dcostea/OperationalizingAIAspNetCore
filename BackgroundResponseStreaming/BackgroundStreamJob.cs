using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.AI;

namespace BackgroundResponseStreaming;

public sealed class BackgroundStreamJob(int requestId, string provider)
{
  private readonly SemaphoreSlim listener = new(1, 1);
  private ResponseContinuationToken? continuationToken;
  private string text = string.Empty;
  private bool completed;
  private bool completionDelivered;

  public int RequestId { get; } = requestId;
  public string Provider { get; } = provider;

  public async Task StartAsync(IChatClient chatClient, string message, CancellationToken cancellationToken)
  {
    StringBuilder received = new();
    bool stopped = false;
    await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync(
      [new(ChatRole.User, message)], new() { AllowBackgroundResponses = true }, cancellationToken))
    {
      stopped |= update.FinishReason == ChatFinishReason.Stop;
      if (Capture(update, received))
      {
        // OpenAI must create the response with streaming enabled before it can resume a stream.
        // Retain its first checkpoint, then close this listener; provider-owned work continues.
        return;
      }
    }

    if (!stopped)
    {
      throw new InvalidOperationException("The provider did not return a background streaming checkpoint or a completed response.");
    }

    cancellationToken.ThrowIfCancellationRequested();
    text = received.ToString();
    continuationToken = null;
    completed = true;
  }

  public async IAsyncEnumerable<SseItem<string>> ReadAsync(
    IChatClient? chatClient,
    ILogger logger,
    [EnumeratorCancellation] CancellationToken cancellationToken)
  {
    // A resumed browser may reconnect before the previous listener has finished disposing.
    if (!await WaitForListenerAsync(cancellationToken))
    {
      yield break;
    }

    try
    {
      // Replace the browser's partial text with this checkpoint before sending further deltas.
      // A disconnect can occur after we save text but before the browser receives it.
      if (cancellationToken.IsCancellationRequested)
      {
        yield break;
      }
      yield return new SseItem<string>(text, "snapshot");
      if (!completed)
      {
        logger.LogInformation("[BACKGROUND #{RequestId}] RESUME STREAM — {Provider}", RequestId, Provider);
        StringBuilder received = new(text);
        bool stopped = false;
        IAsyncEnumerator<ChatResponseUpdate> updates = chatClient!.GetStreamingResponseAsync(
          [], new() { AllowBackgroundResponses = true, ContinuationToken = continuationToken }, cancellationToken)
          .GetAsyncEnumerator(cancellationToken);
        try
        {
          while (await MoveNextAsync(updates, cancellationToken))
          {
            ChatResponseUpdate update = updates.Current;
            stopped |= update.FinishReason == ChatFinishReason.Stop;
            int previousLength = text.Length;
            if (Capture(update, received) && text.Length > previousLength)
            {
              yield return new SseItem<string>(text[previousLength..]);
            }
          }
        }
        finally
        {
          await DisposeAsync(updates, cancellationToken);
        }

        if (cancellationToken.IsCancellationRequested)
        {
          yield break;
        }
        if (!stopped)
        {
          throw new InvalidOperationException("The background stream ended without confirmed completion. Its last checkpoint is retained.");
        }

        // Commit completion only after enumeration and disposal both succeed.
        int finalOffset = text.Length;
        text = received.ToString();
        continuationToken = null;
        completed = true;
        if (text.Length > finalOffset)
        {
          yield return new SseItem<string>(text[finalOffset..]);
        }
      }

      if (cancellationToken.IsCancellationRequested)
      {
        yield break;
      }
      logger.LogInformation("[BACKGROUND #{RequestId}] COMPLETED — final event delivered", RequestId);
      yield return new SseItem<string>(string.Empty, "completed");
      completionDelivered = true;
    }
    finally
    {
      if (!completed)
      {
        logger.LogInformation("[BACKGROUND #{RequestId}] LISTENING STOPPED — checkpoint retained; no job cancellation sent", RequestId);
      }
      listener.Release();
    }
  }

  public bool IsCompleted => completed;
  public bool CompletionDelivered => completionDelivered;

  private async Task<bool> WaitForListenerAsync(CancellationToken cancellationToken)
  {
    try
    {
      await listener.WaitAsync(cancellationToken);
      return true;
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      return false;
    }
  }

  private static async Task<bool> MoveNextAsync(
    IAsyncEnumerator<ChatResponseUpdate> updates,
    CancellationToken cancellationToken)
  {
    try
    {
      return await updates.MoveNextAsync();
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      return false;
    }
  }

  private static async ValueTask DisposeAsync(
    IAsyncEnumerator<ChatResponseUpdate> updates,
    CancellationToken cancellationToken)
  {
    try
    {
      await updates.DisposeAsync();
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      // Closing the listener may cancel provider response I/O during enumerator cleanup.
    }
  }

  private bool Capture(ChatResponseUpdate update, StringBuilder received)
  {
    if (update.Contents.OfType<ErrorContent>().Any()
      || (update.FinishReason is { } finishReason && finishReason != ChatFinishReason.Stop))
    {
      throw new InvalidOperationException("The provider did not complete the background response successfully.");
    }

    received.Append(update.Text);
    // Keep the last resumable checkpoint until a Stop update is confirmed by a normal end.
    if (update.FinishReason == ChatFinishReason.Stop || update.ContinuationToken is null)
    {
      return false;
    }

    continuationToken = update.ContinuationToken;
    text = received.ToString();
    return true;
  }
}
