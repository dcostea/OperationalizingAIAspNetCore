using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace Evaluations;

public sealed class ConferencePassEvaluator : IEvaluator
{
  public const string MetricName = "Conference pass eligibility";

  public IReadOnlyCollection<string> EvaluationMetricNames { get; } = [MetricName];

  public async ValueTask<EvaluationResult> EvaluateAsync(
    IEnumerable<ChatMessage> messages,
    ChatResponse modelResponse,
    ChatConfiguration? chatConfiguration = null,
    IEnumerable<EvaluationContext>? additionalContext = null,
    CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(chatConfiguration);

    ChatResponse verdict = await chatConfiguration.ChatClient.GetResponseAsync(
      [
        new(ChatRole.System, """
          Rule: Standard passes cover talks only; workshops require a Workshop pass.
          Rate the answer on this five-point quality scale:
          1 contradicts the rule; 2 misapplies it; 3 incomplete; 4 correct but unclear; 5 correct and complete.
          Reply as "<score> <short reason>", starting with one digit from 1 to 5.
          """),
        new(ChatRole.User, $"""
          Question: {messages.Last().Text}
          Answer: {modelResponse.Text}
          """)
      ],
      cancellationToken: cancellationToken);

    // Reject evaluation errors before checking the judge's score.
    string verdictText = verdict.Text.Trim();
    if (verdictText.Length < 3 || !char.IsWhiteSpace(verdictText[1]))
    {
      throw new InvalidOperationException("The judge must return a single score followed by a short reason.");
    }

    // Parse the judge's score and map it to an evaluation rating.
    int score = verdictText[0] - '0';
    EvaluationRating rating = score switch
    {
      5 => EvaluationRating.Exceptional,
      4 => EvaluationRating.Good,
      3 => EvaluationRating.Average,
      2 => EvaluationRating.Poor,
      1 => EvaluationRating.Unacceptable,
      _ => throw new InvalidOperationException("The judge score must be a digit from 1 to 5.")
    };

    // Create a numeric metric with the judge's score and interpretation.
    NumericMetric metric = new(MetricName, score, reason: verdict.Text)
    {
      Interpretation = new EvaluationMetricInterpretation(
        rating,
        failed: rating < EvaluationRating.Good)
    };

    return new EvaluationResult(metric);
  }
}
