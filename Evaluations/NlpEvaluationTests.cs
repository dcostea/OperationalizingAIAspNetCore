using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.NLP;
using Xunit;

namespace Evaluations;

public sealed class NlpEvaluationTests
{
  [Theory]
  [InlineData("token budgeting starts at eleven in room b", 1)]
  [InlineData("token budgeting starts at eleven", 0.7692307692307693)]
  [InlineData("the keynote opens the conference", 0)]
  public async Task F1Evaluator_MeasuresTokenOverlap(string answer, double expected)
  {
    // Arrange
    ChatMessage[] messages = [new(ChatRole.User, "When and where is the token budgeting session?")];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, answer));

    F1Evaluator evaluator = new();

    // Act
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      additionalContext: [new F1EvaluatorContext("token budgeting starts at eleven in room b")],
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    NumericMetric metric = result.Get<NumericMetric>(F1Evaluator.F1MetricName);

    // Reject evaluation errors before checking token overlap.
    Assert.False(result.ContainsDiagnostics(diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error));
    Assert.NotNull(metric.Value);
    Assert.InRange(Assert.IsType<double>(metric.Value), 0.0, 1.0);
    Assert.NotNull(metric.Interpretation);

    // Compare the overlap score to six decimal places, not the answer's factual correctness.
    Assert.Equal(expected, Assert.IsType<double>(metric.Value), precision: 6);
  }

  [Fact]
  public async Task F1Evaluator_ReturnsHighOverlapForIncorrectTime()
  {
    // Arrange
    ChatMessage[] messages = [new(ChatRole.User, "When and where is the token budgeting session?")];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, "token budgeting starts at ten in room b"));

    F1Evaluator evaluator = new();

    // Act
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      additionalContext: [new F1EvaluatorContext("token budgeting starts at eleven in room b")],
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    NumericMetric metric = result.Get<NumericMetric>(F1Evaluator.F1MetricName);

    // Reject evaluation errors before checking token overlap.
    Assert.False(result.ContainsDiagnostics(diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error));
    Assert.NotNull(metric.Value);
    Assert.InRange(Assert.IsType<double>(metric.Value), 0.0, 1.0);
    Assert.NotNull(metric.Interpretation);

    // Changing the time still scores above 0.8: overlap does not establish factual correctness.
    Assert.True(metric.Value > 0.8, $"Actual F1 score: {metric.Value}");
  }
}
