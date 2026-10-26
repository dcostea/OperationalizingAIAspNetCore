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
  [InlineData("BLEU")]
  [InlineData("GLEU")]
  [InlineData("F1")]
  public async Task ReferenceOverlap_DistinguishesMatchingPartialAndUnrelatedAnswers(string criterion)
  {
    (IEvaluator evaluator, EvaluationContext context) = Create(criterion, Reference);
    NumericMetric exact = await ScoreAsync(evaluator, context, Reference);
    NumericMetric partial = await ScoreAsync(evaluator, context, "refunds are available within thirty days");
    NumericMetric unrelated = await ScoreAsync(evaluator, context, "blue birds sing above green trees");

    Assert.Equal(1.0, exact.Value!.Value, precision: 6);
    Assert.InRange(partial.Value!.Value, 0.01, 0.99);
    Assert.Equal(0.0, unrelated.Value!.Value, precision: 6);
    Assert.False(exact.Interpretation!.Failed);
    Assert.True(unrelated.Interpretation!.Failed);
  }

  [Fact]
  public async Task F1_MeasuresTokenOverlapRatherThanFactualCorrectness()
  {
    (IEvaluator evaluator, EvaluationContext context) = Create("F1", "refunds are available within thirty days");
    NumericMetric result = await ScoreAsync(evaluator, context, "refunds are not available within thirty days");

    Assert.Equal(12.0 / 13, result.Value!.Value, precision: 6);
    Assert.False(result.Interpretation!.Failed);
  }

  [Theory]
  [InlineData("BLEU")]
  [InlineData("GLEU")]
  public async Task MultipleReferences_AcceptAnExactAlternative(string criterion)
  {
    const string alternative = "request a refund within thirty days of your purchase";
    IEvaluator evaluator = criterion == "BLEU" ? new BLEUEvaluator() : new GLEUEvaluator();
    EvaluationContext context = criterion == "BLEU"
      ? new BLEUEvaluatorContext(Reference, alternative)
      : new GLEUEvaluatorContext(Reference, alternative);

    NumericMetric result = await ScoreAsync(evaluator, context, alternative);

    Assert.Equal(1.0, result.Value!.Value, precision: 6);
    Assert.False(result.Interpretation!.Failed);
  }

  [Theory]
  [InlineData("BLEU")]
  [InlineData("GLEU")]
  [InlineData("F1")]
  public async Task ReferenceOverlap_RequiresTheCorrectReferenceContext(string criterion)
  {
    (IEvaluator evaluator, _) = Create(criterion, Reference);
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, "What is the refund policy?")],
      new(new ChatMessage(ChatRole.Assistant, Reference)),
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = Assert.IsType<NumericMetric>(Assert.Single(result.Metrics).Value);
    Assert.Null(metric.Value);
    Assert.Contains(metric.Diagnostics ?? [], diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
  }

  private static (IEvaluator, EvaluationContext) Create(string criterion, string reference) => criterion switch
  {
    "BLEU" => (new BLEUEvaluator(), new BLEUEvaluatorContext(reference)),
    "GLEU" => (new GLEUEvaluator(), new GLEUEvaluatorContext(reference)),
    "F1" => (new F1Evaluator(), new F1EvaluatorContext(reference)),
    _ => throw new ArgumentOutOfRangeException(nameof(criterion))
  };

  private static async Task<NumericMetric> ScoreAsync(
    IEvaluator evaluator, EvaluationContext context, string candidate)
  {
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, "What is the refund policy?")],
      new(new ChatMessage(ChatRole.Assistant, candidate)),
      additionalContext: [context],
      cancellationToken: TestContext.Current.CancellationToken);
    NumericMetric metric = Assert.IsType<NumericMetric>(Assert.Single(result.Metrics).Value);
    Assert.Equal(Assert.Single(evaluator.EvaluationMetricNames), metric.Name);
    Assert.NotNull(metric.Value);
    Assert.NotNull(metric.Interpretation);
    Assert.DoesNotContain(metric.Diagnostics ?? [], diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
    return metric;
  }
}
