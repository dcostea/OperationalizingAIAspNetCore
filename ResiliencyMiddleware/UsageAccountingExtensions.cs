using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace ResiliencyMiddleware;

/// <summary>
/// Pure middleware function for IChatClient token-usage accounting — no admission control,
/// no rejection, just measurement.
///
/// Local budgets are enforced against ESTIMATED tokens, but the provider bills ACTUAL tokens
/// counted by its tokenizer. This middleware compares both per call and accumulates running
/// totals so the drift between heuristic and reality stays visible.
/// </summary>
public static class UsageAccountingExtensions
{
  /// <summary>
  /// Estimates input tokens as (prompt characters / 4) before the call, reads the actual
  /// <see cref="ChatResponse.Usage"/> reported by the provider after the call, logs the
  /// estimate error, and accumulates totals into <paramref name="state"/>.
  ///
  /// When the provider does not populate <see cref="ChatResponse.Usage"/>, the call is
  /// logged with a warning and only the estimate is recorded.
  /// </summary>
  public static ChatClientBuilder UseUsageAccounting(
    this ChatClientBuilder builder,
    UsageAccountingState state,
    ILogger? logger = null)
  {
    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        IReadOnlyList<ChatMessage> messageList = [.. messages];
        long estimatedInputTokens = NaiveEstimateTokens(messageList);

        ChatResponse response = await innerClient.GetResponseAsync(messageList, options, cancellationToken);

        if (response.Usage is null)
        {
          logger?.LogWarning(
            "[USAGE] Provider reported no usage details; recorded estimate only ({EstimatedInputTokens} estimated input tokens)",
            estimatedInputTokens);

          state.Record(estimatedInputTokens, actualInputTokens: null, actualOutputTokens: null);
          return response;
        }

        long? actualInputTokens = response.Usage.InputTokenCount;
        long? actualOutputTokens = response.Usage.OutputTokenCount;

        if (actualInputTokens is null || actualOutputTokens is null)
        {
          logger?.LogWarning(
            "[USAGE] Provider reported partial usage details; recorded available values only (input {ActualInputTokens}, output {ActualOutputTokens})",
            actualInputTokens,
            actualOutputTokens);
          state.Record(estimatedInputTokens, actualInputTokens, actualOutputTokens);
          return response;
        }

        long inputEstimateError = estimatedInputTokens - actualInputTokens.Value;

        logger?.LogInformation(
          "[USAGE] Input estimated {EstimatedInputTokens}, actual {ActualInputTokens} (error {InputEstimateError:+#;-#;0}); output actual {ActualOutputTokens}; total actual {ActualTotalTokens}",
          estimatedInputTokens,
          actualInputTokens,
          inputEstimateError,
          actualOutputTokens,
          response.Usage.TotalTokenCount ?? actualInputTokens.Value + actualOutputTokens.Value);

        state.Record(estimatedInputTokens, actualInputTokens, actualOutputTokens);
        return response;
      },
      getStreamingResponseFunc: null);
  }

  private static long NaiveEstimateTokens(IEnumerable<ChatMessage> messages) =>
    messages.Sum(message => string.IsNullOrWhiteSpace(message.Text) ? 0L : Math.Max(1L, message.Text.Length / 4L));
}
