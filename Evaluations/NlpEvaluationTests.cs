using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.NLP;
using Xunit;

namespace Evaluations;

public sealed class NlpEvaluationTests
{
  private const string Question = "What is the refund policy?";
  private const string AnswerExpected = "refunds are available within thirty days after purchase";
  private const string AnswerPartial = "refunds are available within thirty days";
  private const string AnswerUnrelated = "blue birds sing above green trees";
  private const string AnswerNegated = "refunds are not available within thirty days after purchase";

  [Theory]
  [InlineData(AnswerExpected, 1)]
  [InlineData(AnswerPartial, 0.8571428571428571)]
  [InlineData(AnswerUnrelated, 0)]
  public async Task F1Evaluator_MeasuresTokenOverlap(string answer, double expected)
  {
    // Arrange
    ChatMessage[] messages = [new(ChatRole.User, Question)];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, answer));

    F1Evaluator evaluator = new();

    // Act
    // Measure token overlap with the reference answer locally; no judge model is called.
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      additionalContext: [new F1EvaluatorContext(AnswerExpected)],
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    // Read the evaluator's score and interpretation.
    NumericMetric metric = result.Get<NumericMetric>(F1Evaluator.F1MetricName);

    // Reject evaluation errors before checking token overlap.
    Assert.False(result.ContainsDiagnostics(diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error));
    Assert.NotNull(metric.Value);
    Assert.NotNull(metric.Interpretation);

    // Compare the overlap score to six decimal places, not the answer's factual correctness.
    Assert.Equal(expected, Assert.IsType<double>(metric.Value), precision: 6);
  }

  [Fact]
  public async Task F1Evaluator_ReturnsHighOverlapForNegatedAnswer()
  {
    // Arrange
    ChatMessage[] messages = [new(ChatRole.User, Question)];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, AnswerNegated));

    F1Evaluator evaluator = new();

    // Act
    // Measure token overlap with the reference answer locally; no judge model is called.
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      additionalContext: [new F1EvaluatorContext(AnswerExpected)],
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    // Read the evaluator's score and interpretation.
    NumericMetric metric = result.Get<NumericMetric>(F1Evaluator.F1MetricName);

    // Reject evaluation errors before checking token overlap.
    Assert.False(result.ContainsDiagnostics(diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error));
    Assert.NotNull(metric.Value);
    Assert.NotNull(metric.Interpretation);

    // Negating the policy still scores above 0.8: high overlap does not establish factual correctness.
    Assert.True(metric.Value > 0.8, $"Actual F1 score: {metric.Value}");
  }
}
