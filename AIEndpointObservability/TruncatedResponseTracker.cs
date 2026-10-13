using Microsoft.Extensions.AI;
using Serilog;
using System.Diagnostics.Metrics;

namespace AIEndpointObservability;

public sealed class TruncatedResponseTracker(Counter<int> truncatedResponseCounter)
{
  public const string MeterName = "CUSTOM_METRICS";
  public const string MetricName = "ai.responses.truncated";

  public async Task<ChatResponse> TrackAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);

    if (response.FinishReason == ChatFinishReason.Length)
    {
      truncatedResponseCounter.Add(1);
      Log.Warning("[CUSTOM METRIC] {MetricName} +1 | response reached the output limit",
        MetricName);
    }

    return response;
  }
}
