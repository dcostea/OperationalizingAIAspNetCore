using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace Evaluations;

public sealed class RefundPolicyEvaluator : IEvaluator
{
  public const string MetricName = "Refund policy compliance";
  private const EvaluationRating PassingRating = EvaluationRating.Good;

  private const string Instructions = """
    Grade the answer against this refund policy: refunds within 30 calendar days after purchase,
    proof of purchase required, money returned to the original payment method.
    Score from 1 to 5: 5 says the same thing with nothing missing and nothing added,
    1 contradicts or ignores the policy.
    Reply with the score, then explain why in one sentence.
    """;

  public IReadOnlyCollection<string> EvaluationMetricNames { get; } = [MetricName];

  public async ValueTask<EvaluationResult> EvaluateAsync(
    IEnumerable<ChatMessage> messages,
    ChatResponse modelResponse,
    ChatConfiguration? chatConfiguration = null,
    IEnumerable<EvaluationContext>? additionalContext = null,
    CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(chatConfiguration);

    // Ask the judge model to score the answer.
    ChatResponse verdict = await chatConfiguration.ChatClient.GetResponseAsync(
      [
        new(ChatRole.System, Instructions),
        new(ChatRole.User, $"Question: {messages.Last().Text}\nAnswer: {modelResponse.Text}")
      ],
      new ChatOptions { Temperature = 0 },
      cancellationToken);

    // The score is the first digit of the reply; the pass threshold is ours, not the judge's.
    int score = verdict.Text.TrimStart()[0] - '0';
    EvaluationRating rating = score switch
    {
      5 => EvaluationRating.Exceptional,
      4 => EvaluationRating.Good,
      3 => EvaluationRating.Average,
      2 => EvaluationRating.Poor,
      _ => EvaluationRating.Unacceptable
    };
    NumericMetric metric = new(MetricName, score, reason: verdict.Text)
    {
      Interpretation = new EvaluationMetricInterpretation(
        rating,
        failed: rating < PassingRating)
    };

    return new EvaluationResult(metric);
  }
}