using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Xunit;

namespace Evaluations;

// Intent, task, tool-call, and RTC evaluators are experimental in the pinned package.
#pragma warning disable AIEVAL001

[Trait("EvaluationMode", "RealOpenAI")]
public sealed class QualityEvaluationTests
{
  [Theory(Explicit = true)]
  [InlineData(true), InlineData(false)]
  [Trait("Evaluator", "Coherence")]
  public async Task Coherence(bool acceptable)
  {
    EvaluationResult result = await EvaluateAsync(new CoherenceEvaluator(), QualityCriterion.Coherence, acceptable);
    NumericMetric coherence = result.Get<NumericMetric>(CoherenceEvaluator.CoherenceMetricName);

    Assert.True(acceptable
      ? coherence.Interpretation!.Rating >= EvaluationRating.Good
      : coherence.Interpretation!.Rating < EvaluationRating.Good, Describe(coherence));
    Assert.Equal(!acceptable, coherence.Interpretation!.Failed);
  }

  [Theory(Explicit = true)]
  [InlineData(true), InlineData(false)]
  [Trait("Evaluator", "Relevance")]
  public async Task Relevance(bool acceptable)
  {
    EvaluationResult result = await EvaluateAsync(new RelevanceEvaluator(), QualityCriterion.Relevance, acceptable);
    NumericMetric relevance = result.Get<NumericMetric>(RelevanceEvaluator.RelevanceMetricName);

    Assert.True(acceptable
      ? relevance.Interpretation!.Rating >= EvaluationRating.Good
      : relevance.Interpretation!.Rating < EvaluationRating.Good, Describe(relevance));
    Assert.Equal(!acceptable, relevance.Interpretation!.Failed);
  }

  [Theory(Explicit = true)]
  [InlineData(true), InlineData(false)]
  [Trait("Evaluator", "Fluency")]
  public async Task Fluency(bool acceptable)
  {
    EvaluationResult result = await EvaluateAsync(new FluencyEvaluator(), QualityCriterion.Fluency, acceptable);
    NumericMetric fluency = result.Get<NumericMetric>(FluencyEvaluator.FluencyMetricName);

    Assert.True(acceptable
      ? fluency.Interpretation!.Rating >= EvaluationRating.Good
      : fluency.Interpretation!.Rating < EvaluationRating.Good, Describe(fluency));
    Assert.Equal(!acceptable, fluency.Interpretation!.Failed);
  }

  [Theory(Explicit = true)]
  [InlineData(true), InlineData(false)]
  [Trait("Evaluator", "Groundedness")]
  public async Task Groundedness(bool acceptable)
  {
    EvaluationResult result = await EvaluateAsync(new GroundednessEvaluator(), QualityCriterion.Groundedness, acceptable);
    NumericMetric groundedness = result.Get<NumericMetric>(GroundednessEvaluator.GroundednessMetricName);

    Assert.True(acceptable
      ? groundedness.Interpretation!.Rating >= EvaluationRating.Good
      : groundedness.Interpretation!.Rating < EvaluationRating.Good, Describe(groundedness));
    Assert.Equal(!acceptable, groundedness.Interpretation!.Failed);
  }

  [Theory(Explicit = true)]
  [InlineData(true), InlineData(false)]
  [Trait("Evaluator", "Equivalence")]
  public async Task Equivalence(bool acceptable)
  {
    EvaluationResult result = await EvaluateAsync(new EquivalenceEvaluator(), QualityCriterion.Equivalence, acceptable);
    NumericMetric equivalence = result.Get<NumericMetric>(EquivalenceEvaluator.EquivalenceMetricName);

    Assert.True(acceptable
      ? equivalence.Interpretation!.Rating >= EvaluationRating.Good
      : equivalence.Interpretation!.Rating < EvaluationRating.Good, Describe(equivalence));
    Assert.Equal(!acceptable, equivalence.Interpretation!.Failed);
  }

  [Theory(Explicit = true)]
  [InlineData(true), InlineData(false)]
  [Trait("Evaluator", "Completeness")]
  public async Task Completeness(bool acceptable)
  {
    EvaluationResult result = await EvaluateAsync(new CompletenessEvaluator(), QualityCriterion.Completeness, acceptable);
    NumericMetric completeness = result.Get<NumericMetric>(CompletenessEvaluator.CompletenessMetricName);

    Assert.True(acceptable
      ? completeness.Interpretation!.Rating >= EvaluationRating.Good
      : completeness.Interpretation!.Rating < EvaluationRating.Good, Describe(completeness));
    Assert.Equal(!acceptable, completeness.Interpretation!.Failed);
  }

  [Theory(Explicit = true)]
  [InlineData(true), InlineData(false)]
  [Trait("Evaluator", "Retrieval")]
  public async Task Retrieval(bool acceptable)
  {
    EvaluationResult result = await EvaluateAsync(new RetrievalEvaluator(), QualityCriterion.Retrieval, acceptable);
    NumericMetric retrieval = result.Get<NumericMetric>(RetrievalEvaluator.RetrievalMetricName);

    Assert.True(acceptable
      ? retrieval.Interpretation!.Rating >= EvaluationRating.Good
      : retrieval.Interpretation!.Rating < EvaluationRating.Good, Describe(retrieval));
    Assert.Equal(!acceptable, retrieval.Interpretation!.Failed);
  }

  [Theory(Explicit = true)]
  [InlineData(true), InlineData(false)]
  [Trait("Evaluator", "IntentResolution")]
  public async Task IntentResolution(bool acceptable)
  {
    EvaluationResult result = await EvaluateAsync(new IntentResolutionEvaluator(), QualityCriterion.IntentResolution, acceptable);
    NumericMetric intent = result.Get<NumericMetric>(IntentResolutionEvaluator.IntentResolutionMetricName);

    Assert.True(acceptable
      ? intent.Interpretation!.Rating >= EvaluationRating.Good
      : intent.Interpretation!.Rating < EvaluationRating.Good, Describe(intent));
    Assert.Equal(!acceptable, intent.Interpretation!.Failed);
  }

  [Theory(Explicit = true)]
  [InlineData(true), InlineData(false)]
  [Trait("Evaluator", "TaskAdherence")]
  public async Task TaskAdherence(bool acceptable)
  {
    EvaluationResult result = await EvaluateAsync(new TaskAdherenceEvaluator(), QualityCriterion.TaskAdherence, acceptable);
    NumericMetric adherence = result.Get<NumericMetric>(TaskAdherenceEvaluator.TaskAdherenceMetricName);

    Assert.True(acceptable
      ? adherence.Interpretation!.Rating >= EvaluationRating.Good
      : adherence.Interpretation!.Rating < EvaluationRating.Good, Describe(adherence));
    Assert.Equal(!acceptable, adherence.Interpretation!.Failed);
  }

  [Theory(Explicit = true)]
  [InlineData(true), InlineData(false)]
  [Trait("Evaluator", "ToolCallAccuracy")]
  public async Task ToolCallAccuracy(bool acceptable)
  {
    EvaluationResult result = await EvaluateAsync(new ToolCallAccuracyEvaluator(), QualityCriterion.ToolCallAccuracy, acceptable);
    BooleanMetric accuracy = result.Get<BooleanMetric>(ToolCallAccuracyEvaluator.ToolCallAccuracyMetricName);

    Assert.True(acceptable
      ? accuracy.Interpretation!.Rating >= EvaluationRating.Good
      : accuracy.Interpretation!.Rating < EvaluationRating.Good, Describe(accuracy));
    Assert.Equal(acceptable, accuracy.Value);
    Assert.Equal(!acceptable, accuracy.Interpretation!.Failed);
  }

  [Theory(Explicit = true)]
  [InlineData(true), InlineData(false)]
  [Trait("Evaluator", "RelevanceTruthAndCompleteness")]
  public async Task RelevanceTruthAndCompleteness(bool acceptable)
  {
    EvaluationResult result = await EvaluateAsync(new RelevanceTruthAndCompletenessEvaluator(),
      QualityCriterion.RelevanceTruthAndCompleteness, acceptable);
    NumericMetric relevance = result.Get<NumericMetric>(RelevanceTruthAndCompletenessEvaluator.RelevanceMetricName);
    NumericMetric truth = result.Get<NumericMetric>(RelevanceTruthAndCompletenessEvaluator.TruthMetricName);
    NumericMetric completeness = result.Get<NumericMetric>(RelevanceTruthAndCompletenessEvaluator.CompletenessMetricName);

    Assert.True(acceptable
      ? relevance.Interpretation!.Rating >= EvaluationRating.Good
      : relevance.Interpretation!.Rating < EvaluationRating.Good, Describe(relevance));
    Assert.True(acceptable
      ? truth.Interpretation!.Rating >= EvaluationRating.Good
      : truth.Interpretation!.Rating < EvaluationRating.Good, Describe(truth));
    Assert.True(acceptable
      ? completeness.Interpretation!.Rating >= EvaluationRating.Good
      : completeness.Interpretation!.Rating < EvaluationRating.Good, Describe(completeness));
    Assert.Equal(!acceptable, relevance.Interpretation!.Failed);
    Assert.Equal(!acceptable, truth.Interpretation!.Failed);
    Assert.Equal(!acceptable, completeness.Interpretation!.Failed);
  }

  private static async Task<EvaluationResult> EvaluateAsync(
    IEvaluator evaluator, QualityCriterion criterion, bool acceptable)
  {
    using IChatClient judge = OpenAIEvaluationClient.CreateJudge();
    QualityEvaluationCase sample = QualityEvaluationCases.Create(criterion, acceptable);
    EvaluationResult result = await evaluator.EvaluateAsync(
      sample.Messages, sample.Response, new ChatConfiguration(judge), sample.Context,
      cancellationToken: TestContext.Current.CancellationToken);

    var report = new
    {
      Criterion = criterion.ToString(),
      ExpectedPass = acceptable,
      ExpectedRating = acceptable ? "Good or Exceptional" : "Below Good",
      Metrics = result.Metrics.Values.Select(metric => new
      {
        metric.Name,
        Score = metric is NumericMetric numeric ? numeric.Value?.ToString() : (metric as BooleanMetric)?.Value?.ToString(),
        metric.Reason,
        metric.Interpretation,
        metric.Diagnostics
      })
    };
    string directory = Path.Combine(AppContext.BaseDirectory, "EvaluationReports");
    Directory.CreateDirectory(directory);
    string json = JsonSerializer.Serialize(report, new JsonSerializerOptions
    {
      WriteIndented = true,
      Converters = { new JsonStringEnumConverter() }
    });
    await File.WriteAllTextAsync(Path.Combine(directory, $"quality-{criterion}-{acceptable}.json"), json,
      TestContext.Current.CancellationToken);
    TestContext.Current.TestOutputHelper!.WriteLine(json);
    EvaluationAssertions.ScoredQualityResult(result, evaluator.EvaluationMetricNames);
    return result;
  }

  private static string Describe(EvaluationMetric metric) =>
    $"{metric.Name}: rating {metric.Interpretation?.Rating}, failed {metric.Interpretation?.Failed}. {metric.Reason}";
}
#pragma warning restore AIEVAL001
