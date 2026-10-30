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
    F1Evaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, Question)],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      additionalContext: [new F1EvaluatorContext(AnswerExpected)],
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = result.Get<NumericMetric>(F1Evaluator.F1MetricName);

    Assert.Equal(expected, Assert.IsType<double>(metric.Value), precision: 6);
    Assert.NotNull(metric.Interpretation);
    Assert.False(result.ContainsDiagnostics(diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error));
  }

  [Fact]
  public async Task F1Evaluator_ReturnsHighOverlapForNegatedAnswer()
  {
    F1Evaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, Question)],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, AnswerNegated)),
      additionalContext: [new F1EvaluatorContext(AnswerExpected)],
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = result.Get<NumericMetric>(F1Evaluator.F1MetricName);

    Assert.NotNull(metric.Value);
    Assert.True(metric.Value > 0.8, $"Actual F1 score: {metric.Value}");
    Assert.NotNull(metric.Interpretation);
    Assert.False(result.ContainsDiagnostics(diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error));
  }
}
