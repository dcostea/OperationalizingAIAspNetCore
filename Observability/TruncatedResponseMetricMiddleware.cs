using Microsoft.Extensions.AI;
using System.Diagnostics.Metrics;

namespace Observability;

public sealed class TruncatedResponseMetricMiddleware(Counter<int> truncatedResponseCounter)
{
  public const string MeterName = "OperationalizingAIAspNetCore.CustomMetrics";
  public const string MetricName = "app.ai.responses.truncated";

  public async Task<ChatResponse> InvokeAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient nextClient,
    CancellationToken cancellationToken)
  {
    ChatResponse response = await nextClient.GetResponseAsync(messages, options, cancellationToken);

    if (response.FinishReason == ChatFinishReason.Length)
    {
      truncatedResponseCounter.Add(1);
    }

    return response;
  }
}
