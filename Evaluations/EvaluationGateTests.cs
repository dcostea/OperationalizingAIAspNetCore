using System.Reflection;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.NLP;
using Xunit;
using Xunit.Sdk;

namespace Evaluations;

[Trait("EvaluationMode", "Deterministic")]
public sealed class EvaluationGateTests
{
  [Theory]
  [InlineData("missing-metric")]
  [InlineData("wrong-name")]
  [InlineData("missing-score")]
  [InlineData("missing-interpretation")]
  [InlineData("unknown")]
  [InlineData("inconclusive")]
  [InlineData("error-diagnostic")]
  [InlineData("out-of-range")]
  [InlineData("wrong-type")]
  public void QualityGate_RejectsUnusableResults(string fault)
  {
    NumericMetric metric = new("Criterion", 4)
    {
      Interpretation = new(EvaluationRating.Good, failed: false)
    };
    EvaluationResult result = new(metric);
    switch (fault)
    {
      case "missing-metric": result = new(); break;
      case "wrong-name": result = new(new NumericMetric("Unexpected", 4)); break;
      case "missing-score": metric.Value = null; break;
      case "missing-interpretation": metric.Interpretation = null; break;
      case "unknown": metric.Interpretation = new(EvaluationRating.Unknown); break;
      case "inconclusive": metric.Interpretation = new(EvaluationRating.Inconclusive); break;
      case "error-diagnostic": metric.AddDiagnostics(EvaluationDiagnostic.Error("The judge response was invalid.")); break;
      case "out-of-range": metric.Value = 6; break;
      case "wrong-type": result = new(new StringMetric("Criterion", "4") { Interpretation = metric.Interpretation }); break;
    }

    Exception? invalidScore = Record.Exception(() => EvaluationAssertions.ScoredQualityResult(result, ["Criterion"]));
    Exception? invalidGate = Record.Exception(() => EvaluationAssertions.QualityResult(result, ["Criterion"], expectedPass: true));

    Assert.IsAssignableFrom<XunitException>(invalidScore);
    Assert.IsAssignableFrom<XunitException>(invalidGate);
  }

  [Fact]
  public void NlpExamples_CoverEveryConcreteEvaluatorInThePinnedPackage()
  {
    string[] available = typeof(BLEUEvaluator).Assembly.GetExportedTypes()
      .Where(type => typeof(IEvaluator).IsAssignableFrom(type) && !type.IsAbstract)
      .Select(type => type.Name).Order().ToArray();
    Assert.Equal([nameof(BLEUEvaluator), nameof(F1Evaluator), nameof(GLEUEvaluator)], available);
  }

  [Fact]
  public void QualityCriteria_HaveDedicatedLiveTests()
  {
    string[] expected = Enum.GetNames<QualityCriterion>().Order().ToArray();
    string[] liveMethods = typeof(QualityEvaluationTests).GetMethods()
      .Where(method => method.GetCustomAttribute<FactAttribute>() is not null)
      .Select(method => method.Name).Order().ToArray();

    Assert.Equal(expected, liveMethods);
  }

  [Fact]
  public void ProviderTests_RequireExplicitOptInEvenWhenCredentialsExist()
  {
    Type[] liveTestClasses = [typeof(RealOpenAIEvaluationTests), typeof(QualityEvaluationTests), typeof(SafetyEvaluationTests)];
    foreach (Type type in liveTestClasses)
    {
      var tests = type.GetMethods().Select(method => new { method.Name, Attribute = method.GetCustomAttribute<FactAttribute>() })
        .Where(test => test.Attribute is not null).ToArray();
      Assert.NotEmpty(tests);
      Assert.All(tests, test => Assert.True(test.Attribute!.Explicit, $"{type.Name}.{test.Name} must be explicit."));
    }
  }
}
