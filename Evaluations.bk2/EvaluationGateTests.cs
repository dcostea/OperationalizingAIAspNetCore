using System.Reflection;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Xunit;
using Xunit.Sdk;

namespace Evaluations;

[Trait("EvaluationMode", "Deterministic")]
public sealed class EvaluationGateTests
{
  [Theory]
  [InlineData(4, EvaluationRating.Good)]
  [InlineData(5, EvaluationRating.Exceptional)]
  public void QualityGate_AcceptsGoodOrBetterJudgments(double score, EvaluationRating rating)
  {
    EvaluationResult result = CreateResult();
    foreach (NumericMetric metric in result.Metrics.Values)
    {
      metric.Value = score;
      metric.Interpretation = new(rating, failed: false);
    }

    RefundEvaluationTests.AssertAccepted(result);
  }

  [Theory]
  [InlineData("Groundedness", 1, EvaluationRating.Unacceptable, true)]
  [InlineData("Completeness", 1, EvaluationRating.Unacceptable, true)]
  [InlineData("Groundedness", 3, EvaluationRating.Average, false)]
  [InlineData("Completeness", 3, EvaluationRating.Average, false)]
  [InlineData("Groundedness", 4, EvaluationRating.Good, true)]
  [InlineData("Completeness", 4, EvaluationRating.Good, true)]
  public void QualityGate_RejectsEitherFailingMetric(string name, double score, EvaluationRating rating, bool failed)
  {
    EvaluationResult result = CreateResult();
    NumericMetric metric = result.Get<NumericMetric>(name);
    metric.Value = score;
    metric.Interpretation = new(rating, failed: failed);

    RefundEvaluationTests.AssertScored(result);
    Exception? rejection = Record.Exception(() => RefundEvaluationTests.AssertAccepted(result));

    XunitException assertion = Assert.IsAssignableFrom<XunitException>(rejection);
    Assert.Contains(name, assertion.Message);
  }

  [Theory]
  [InlineData("empty")]
  [InlineData("missing-metric")]
  [InlineData("wrong-name")]
  [InlineData("missing-score")]
  [InlineData("missing-interpretation")]
  [InlineData("unknown")]
  [InlineData("inconclusive")]
  [InlineData("error-diagnostic")]
  [InlineData("too-small")]
  [InlineData("too-large")]
  [InlineData("not-a-number")]
  [InlineData("infinite")]
  [InlineData("wrong-type")]
  public void QualityGate_RejectsUnusableJudgmentsBeforeClassifyingAnswers(string fault)
  {
    foreach (string name in new[] { GroundednessEvaluator.GroundednessMetricName, CompletenessEvaluator.CompletenessMetricName })
    {
      EvaluationResult result = CreateResult();
      NumericMetric metric = result.Get<NumericMetric>(name);
      switch (fault)
      {
        case "empty": result = new(); break;
        case "missing-metric": result = new(result.Metrics.Values.Where(item => item.Name != name).ToArray()); break;
        case "wrong-name":
          result = new(result.Metrics.Values.Select(item => item == metric
            ? new NumericMetric("Unexpected", 4) { Interpretation = metric.Interpretation } : item).ToArray());
          break;
        case "missing-score": metric.Value = null; break;
        case "missing-interpretation": metric.Interpretation = null; break;
        case "unknown": metric.Interpretation = new(EvaluationRating.Unknown); break;
        case "inconclusive": metric.Interpretation = new(EvaluationRating.Inconclusive); break;
        case "error-diagnostic": metric.AddDiagnostics(EvaluationDiagnostic.Error("The judge response was invalid.")); break;
        case "too-small": metric.Value = 0; break;
        case "too-large": metric.Value = 6; break;
        case "not-a-number": metric.Value = double.NaN; break;
        case "infinite": metric.Value = double.PositiveInfinity; break;
        case "wrong-type":
          result = new(result.Metrics.Values.Select(item => item == metric
            ? new StringMetric(name, "4") { Interpretation = metric.Interpretation } : item).ToArray());
          break;
        default: throw new ArgumentOutOfRangeException(nameof(fault));
      }

      Assert.IsAssignableFrom<XunitException>(Record.Exception(() => RefundEvaluationTests.AssertScored(result)));
      Assert.IsAssignableFrom<XunitException>(Record.Exception(() => RefundEvaluationTests.AssertAccepted(result)));
    }
  }

  [Fact]
  public void QualityGate_AllowsWarningDiagnosticsWithUsableScores()
  {
    EvaluationResult result = CreateResult();
    foreach (EvaluationMetric metric in result.Metrics.Values)
      metric.AddDiagnostics(EvaluationDiagnostic.Warning("Offline diagnostic: review the reference policy."));

    RefundEvaluationTests.AssertAccepted(result);
  }

  [Fact]
  public void ProviderTests_RequireExplicitOptInEvenWhenCredentialsExist()
  {
    var tests = typeof(RefundEvaluationTests).GetMethods()
      .Select(method => new { method.Name, Attribute = method.GetCustomAttribute<FactAttribute>() })
      .Where(test => test.Attribute is not null).ToArray();

    Assert.Equal(2, tests.Length);
    Assert.All(tests, test => Assert.True(test.Attribute!.Explicit, $"{test.Name} must be explicit."));
  }

  private static EvaluationResult CreateResult() => new(
    new NumericMetric(GroundednessEvaluator.GroundednessMetricName, 4, "Offline gate-contract score.")
    {
      Interpretation = new(EvaluationRating.Good, failed: false)
    },
    new NumericMetric(CompletenessEvaluator.CompletenessMetricName, 4, "Offline gate-contract score.")
    {
      Interpretation = new(EvaluationRating.Good, failed: false)
    });
}
