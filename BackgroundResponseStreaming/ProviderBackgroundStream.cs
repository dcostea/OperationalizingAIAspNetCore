using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Serilog;

namespace BackgroundResponseStreaming;

internal static class ProviderBackgroundStream
{
  public static async IAsyncEnumerable<ChatResponseUpdate> ResumeAsync(
    IChatClient chatClient,
    ResponseContinuationToken? continuationToken,
    [EnumeratorCancellation] CancellationToken cancellationToken)
  {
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
        Log.Information("[BACKGROUND] DELIVERY STOPPED AFTER PROVIDER UPDATES — continuation token retained for resume");
      }
      else if (cancellationToken.IsCancellationRequested)
      {
        Log.Information("[BACKGROUND] DELIVERY STOPPED BEFORE FIRST PROVIDER UPDATE — saved continuation token remains available");
      }
    }
  }
}
