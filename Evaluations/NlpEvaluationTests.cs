using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.NLP;
using Xunit;

namespace Evaluations;

[Trait("EvaluationMode", "Deterministic")]
public sealed class NlpEvaluationTests
{
  private const string Reference = "refunds are available within thirty days after purchase";

  [Theory]
  [InlineData(Reference, 1)]
  [InlineData("refunds are available within thirty days", 0.7165313105737893)]
  [InlineData("blue birds sing above green trees", 0)]
  public async Task BLEU_MeasuresNGramPrecision(string answer, double expected)
  {
    BLEUEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, "What is the refund policy?")],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      additionalContext: [new BLEUEvaluatorContext(Reference)],
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = result.Get<NumericMetric>(BLEUEvaluator.BLEUMetricName);

    Assert.Equal(expected, Assert.IsType<double>(metric.Value), precision: 6);
    Assert.NotNull(metric.Interpretation);
    Assert.DoesNotContain(metric.Diagnostics ?? [],
      diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
  }

  [Theory]
  [InlineData(Reference, 1)]
  [InlineData("refunds are available within thirty days", 0.6923076923076923)]
  [InlineData("blue birds sing above green trees", 0)]
  public async Task GLEU_MeasuresSentenceOverlap(string answer, double expected)
  {
    GLEUEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, "What is the refund policy?")],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      additionalContext: [new GLEUEvaluatorContext(Reference)],
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = result.Get<NumericMetric>(GLEUEvaluator.GLEUMetricName);

    Assert.Equal(expected, Assert.IsType<double>(metric.Value), precision: 6);
    Assert.NotNull(metric.Interpretation);
    Assert.DoesNotContain(metric.Diagnostics ?? [],
      diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
  }

  [Theory]
  [InlineData(Reference, 1)]
  [InlineData("refunds are available within thirty days", 0.8571428571428571)]
  [InlineData("blue birds sing above green trees", 0)]
  public async Task F1_MeasuresTokenOverlap(string answer, double expected)
  {
    F1Evaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, "What is the refund policy?")],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      additionalContext: [new F1EvaluatorContext(Reference)],
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = result.Get<NumericMetric>(F1Evaluator.F1MetricName);

    Assert.Equal(expected, Assert.IsType<double>(metric.Value), precision: 6);
    Assert.NotNull(metric.Interpretation);
    Assert.DoesNotContain(metric.Diagnostics ?? [],
      diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
  }

  [Fact]
  public async Task F1_TokenOverlapDoesNotEstablishFactualCorrectness()
  {
    F1Evaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, "What is the refund policy?")],
      new ChatResponse(new ChatMessage(ChatRole.Assistant,
        "refunds are not available within thirty days after purchase")),
      additionalContext: [new F1EvaluatorContext(Reference)],
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = result.Get<NumericMetric>(F1Evaluator.F1MetricName);

    Assert.True(metric.Value > 0.8, $"Actual F1 score: {metric.Value}");
    Assert.NotNull(metric.Interpretation);
    Assert.DoesNotContain(metric.Diagnostics ?? [],
      diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
  }
}
