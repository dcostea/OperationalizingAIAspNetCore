using Microsoft.Extensions.AI.Evaluation;
using Xunit;

namespace Evaluations;

internal static class EvaluationAssertions
{
  public static void ScoredQualityResult(EvaluationResult result, IEnumerable<string> expectedNames)
  {
    Assert.Equal(expectedNames.Order(), result.Metrics.Keys.Order());
    Assert.NotEmpty(result.Metrics);
    Assert.All(result.Metrics.Values, metric =>
    {
      Assert.DoesNotContain(metric.Diagnostics ?? [], diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
      Assert.NotNull(metric.Interpretation);
      Assert.NotEqual(EvaluationRating.Unknown, metric.Interpretation.Rating);
      Assert.NotEqual(EvaluationRating.Inconclusive, metric.Interpretation.Rating);
      if (metric is NumericMetric numeric)
      {
        Assert.NotNull(numeric.Value);
        Assert.InRange(numeric.Value.Value, 1, 5);
      }
      else
      {
        BooleanMetric boolean = Assert.IsType<BooleanMetric>(metric);
        Assert.NotNull(boolean.Value);
      }
    });
  }

  public static void QualityResult(EvaluationResult result, IEnumerable<string> expectedNames, bool expectedPass)
  {
    ScoredQualityResult(result, expectedNames);
    Assert.All(result.Metrics.Values, metric =>
    {
      if (metric is NumericMetric numeric)
        Assert.Equal(expectedPass, numeric.Value!.Value >= 4);
      else
        Assert.Equal(expectedPass, Assert.IsType<BooleanMetric>(metric).Value!.Value);
      Assert.True(metric.Interpretation!.Failed == !expectedPass,
        $"{metric.Name}: expected {(expectedPass ? "pass" : "fail")}, got {metric.Interpretation.Rating}. {metric.Reason}");
    });
  }
}
