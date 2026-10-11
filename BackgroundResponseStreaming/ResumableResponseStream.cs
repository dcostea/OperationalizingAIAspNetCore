using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Serilog;

namespace BackgroundResponseStreaming;

public sealed class ResumableResponseStream(
  StreamingResponse response,
  Action<StreamingResponse>? responseChanged = null)
{
  public StreamingResponse Response { get; private set; } = response;

  public static async Task<StreamingResponse> CaptureContinuationTokenAsync(
    IChatClient chatClient,
    string message,
    CancellationToken cancellationToken)
  {
    string savedText = string.Empty;

    // Start the provider-owned response and read only until its first continuation token is available.
    await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync(
      [new(ChatRole.User, message)],
      new() { AllowBackgroundResponses = true },
      cancellationToken))
    {
      savedText += update.Text;

      if (update.ContinuationToken is not null)
      {
        Log.Information("[CONTINUATION SAVED] Provider response continues in background");
        return new(update.ContinuationToken, savedText, IsCompleted: false);
      }

      if (update.FinishReason == ChatFinishReason.Stop)
      {
        return new(ContinuationToken: null, savedText, IsCompleted: true);
      }
    }

    throw new InvalidOperationException(
      "The provider did not return a continuation token or a completed response.");
  }

  public async IAsyncEnumerable<SseItem<string>> ResumeResponseStreamAsync(
    IChatClient chatClient,
    [EnumeratorCancellation] CancellationToken cancellationToken)
  {
    // Begin browser delivery with the API-owned snapshot.
    yield return new SseItem<string>(Response.Text, "snapshot");

    if (Response.IsCompleted)
    {
      yield return CompletedEvent();
      yield break;
    }

    Log.Information("[PROVIDER RESUME] API -> provider from continuation token");
    string receivedText = Response.Text;
    bool providerCompleted = false;

    await foreach (ChatResponseUpdate update in ResumeProviderUpdatesAsync(
      chatClient, Response.ContinuationToken, cancellationToken))
    {
      receivedText += update.Text;

      if (update.ContinuationToken is not null)
      {
        // Commit text and token together so the next connection resumes from matching state.
        string delta = receivedText[Response.Text.Length..];
        UpdateResponse(Response with
        {
          ContinuationToken = update.ContinuationToken,
          Text = receivedText
        });

        if (delta.Length > 0)
        {
          yield return new SseItem<string>(delta);
        }
      }

      providerCompleted |= update.FinishReason == ChatFinishReason.Stop;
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

    string finalDelta = receivedText[Response.Text.Length..];
    UpdateResponse(Response with
    {
      ContinuationToken = null,
      Text = receivedText,
      IsCompleted = true
    });

    if (finalDelta.Length > 0)
    {
      yield return new SseItem<string>(finalDelta);
    }

    yield return CompletedEvent();
  }

  private void UpdateResponse(StreamingResponse response)
  {
    Response = response;
    responseChanged?.Invoke(response);
  }

  private static SseItem<string> CompletedEvent()
  {
    Log.Information("[SSE COMPLETED] Provider response final event delivered to browser");
    return new(string.Empty, "completed");
  }

  private static async IAsyncEnumerable<ChatResponseUpdate> ResumeProviderUpdatesAsync(
    IChatClient chatClient,
    ResponseContinuationToken? continuationToken,
    [EnumeratorCancellation] CancellationToken cancellationToken)
  {
    // Resume provider-owned work from API-retained state; stopping SSE delivery does not cancel the provider response.
    IAsyncEnumerator<ChatResponseUpdate> updates = chatClient.GetStreamingResponseAsync(
      [],
      new() { AllowBackgroundResponses = true, ContinuationToken = continuationToken },
      cancellationToken).GetAsyncEnumerator(cancellationToken);
    bool providerUpdateReceived = false;

    try
    {
      while (!cancellationToken.IsCancellationRequested)
      {
        bool hasUpdate;
        try
        {
          hasUpdate = await updates.MoveNextAsync();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
          yield break;
        }

        if (!hasUpdate)
        {
          yield break;
        }

        providerUpdateReceived = true;
        yield return updates.Current;
      }
    }
    finally
    {
      try
      {
        await updates.DisposeAsync();
      }
      catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
      {
        // OpenAI cleanup can observe the closed browser connection as cancellation.
      }

      if (cancellationToken.IsCancellationRequested && providerUpdateReceived)
      {
        Log.Information("[PROVIDER READ STOPPED] Continuation token retained after provider updates");
      }
      else if (cancellationToken.IsCancellationRequested)
      {
        Log.Information("[PROVIDER READ STOPPED] Saved continuation token retained before first provider update");
      }
    }
  }
}
