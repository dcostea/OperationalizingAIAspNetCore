using Microsoft.Extensions.AI;
using System.Diagnostics.Metrics;

namespace Observability;

public sealed class TruncatedResponseMiddleware(Counter<int> truncatedResponseCounter)
{
  public const string MeterName = "OperationalizingAIAspNetCore.CustomMetrics";
  public const string MetricName = "app.ai.responses.truncated";

  public async Task<ChatResponse> InvokeAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);

    if (response.FinishReason == ChatFinishReason.Length)
    {
      truncatedResponseCounter.Add(1);
    }

    return response;
  }
}
