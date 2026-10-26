using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Xunit;

namespace Evaluations;

[Trait("EvaluationMode", "Deterministic")]
public sealed class QualityEvaluationContractTests
{
  public static IEnumerable<object[]> Criteria => Enum.GetValues<QualityCriterion>().Select(value => new object[] { value });

  [Theory]
  [MemberData(nameof(Criteria))]
  public async Task BuiltInEvaluator_ParsesPassingAndFailingJudgeScores(QualityCriterion criterion)
  {
    // These responses test evaluator wiring, parsing, and gates, not a judge's semantic accuracy.
    foreach (bool acceptable in new[] { true, false })
    {
      QualityEvaluationCase sample = QualityEvaluationCases.Create(criterion, acceptable);
      using ScriptedJudge judge = new(JudgeResponse(criterion, acceptable));
      EvaluationResult result = await sample.Evaluator.EvaluateAsync(
        sample.Messages, sample.Response, new ChatConfiguration(judge), sample.Context,
        TestContext.Current.CancellationToken);

      Assert.Equal(1, judge.Calls);
      Assert.NotEmpty(judge.Messages);
      Assert.Contains(judge.Messages, message => message.Text.Contains("refund", StringComparison.OrdinalIgnoreCase));
      EvaluationAssertions.QualityResult(result, sample.Evaluator.EvaluationMetricNames, acceptable);
      Assert.All(result.Metrics.Values, metric =>
      {
        if (criterion == QualityCriterion.ToolCallAccuracy)
          Assert.Equal(acceptable, Assert.IsType<BooleanMetric>(metric).Value);
        else
          Assert.Equal(acceptable ? 5 : 1, Assert.IsType<NumericMetric>(metric).Value);
      });
    }
  }

  [Theory]
  [MemberData(nameof(Criteria))]
  public async Task BuiltInEvaluator_ReportsMalformedJudgeOutputInsteadOfPassing(QualityCriterion criterion)
  {
    QualityEvaluationCase sample = QualityEvaluationCases.Create(criterion, true);
    using ScriptedJudge judge = new("not a score or JSON");
    EvaluationResult result = await sample.Evaluator.EvaluateAsync(
      sample.Messages, sample.Response, new ChatConfiguration(judge), sample.Context,
      TestContext.Current.CancellationToken);

    int expectedCalls = criterion is QualityCriterion.IntentResolution or QualityCriterion.RelevanceTruthAndCompleteness ? 2 : 1;
    Assert.Equal(expectedCalls, judge.Calls);
    Assert.Equal(sample.Evaluator.EvaluationMetricNames.Order(), result.Metrics.Keys.Order());
    Assert.Contains(result.Metrics.Values, metric =>
      metric.Diagnostics?.Any(diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error) is true);
    Assert.All(result.Metrics.Values, metric =>
    {
      Assert.NotNull(metric.Interpretation);
      Assert.True(metric.Interpretation.Failed);
    });
  }

  [Theory]
  [InlineData(QualityCriterion.Groundedness)]
  [InlineData(QualityCriterion.Equivalence)]
  [InlineData(QualityCriterion.Completeness)]
  [InlineData(QualityCriterion.Retrieval)]
  [InlineData(QualityCriterion.ToolCallAccuracy)]
  public async Task ContextDependentEvaluator_RejectsMissingContextBeforeJudgeCall(QualityCriterion criterion)
  {
    QualityEvaluationCase sample = QualityEvaluationCases.Create(criterion, true);
    using ScriptedJudge judge = new(JudgeResponse(criterion, true));
    EvaluationResult result = await sample.Evaluator.EvaluateAsync(
      sample.Messages, sample.Response, new ChatConfiguration(judge),
      cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal(0, judge.Calls);
    Assert.Contains(result.Metrics.Values, metric =>
      metric.Diagnostics?.Any(diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error) is true);
  }

  [Theory]
  [InlineData(1, EvaluationRating.Unacceptable, false)]
  [InlineData(2, EvaluationRating.Poor, false)]
  [InlineData(3, EvaluationRating.Average, false)]
  [InlineData(4, EvaluationRating.Good, true)]
  [InlineData(5, EvaluationRating.Exceptional, true)]
  public async Task NumericQualityGate_UsesOrderedRatingsAndFourAsThePassingBoundary(
    int score, EvaluationRating expectedRating, bool expectedPass)
  {
    using ScriptedJudge judge = new($"<S1>Calibration score.</S1><S2>{score}</S2>");
    EvaluationResult result = await new RelevanceEvaluator().EvaluateAsync(
      [new(ChatRole.User, "What is the refund deadline?")],
      new(new ChatMessage(ChatRole.Assistant, "Thirty days.")), new ChatConfiguration(judge),
      cancellationToken: TestContext.Current.CancellationToken);
    EvaluationAssertions.QualityResult(result, [RelevanceEvaluator.RelevanceMetricName], expectedPass);
    NumericMetric relevance = result.Get<NumericMetric>(RelevanceEvaluator.RelevanceMetricName);
    Assert.Equal(expectedRating, relevance.Interpretation!.Rating);
    Assert.True(expectedPass
      ? relevance.Interpretation.Rating >= EvaluationRating.Good
      : relevance.Interpretation.Rating < EvaluationRating.Good);
  }

  [Fact]
  public void QualityCases_CoverEveryConcreteEvaluatorInThePinnedPackage()
  {
    Type[] available = typeof(CoherenceEvaluator).Assembly.GetExportedTypes()
      .Where(type => typeof(IEvaluator).IsAssignableFrom(type) && !type.IsAbstract)
      .OrderBy(type => type.FullName).ToArray();
    Type[] covered = Enum.GetValues<QualityCriterion>()
      .Select(criterion => QualityEvaluationCases.Create(criterion, true).Evaluator.GetType())
      .OrderBy(type => type.FullName).ToArray();
    Assert.Equal(available, covered);
  }

  private static string JudgeResponse(QualityCriterion criterion, bool acceptable)
  {
    int score = acceptable ? 5 : 1;
    return criterion switch
    {
      QualityCriterion.Equivalence => score.ToString(),
      QualityCriterion.ToolCallAccuracy => $"<S1>Scripted tool-call judgment.</S1><S2>{acceptable}</S2>",
      QualityCriterion.IntentResolution => JsonSerializer.Serialize(new
      {
        explanation = "Scripted intent judgment.", conversation_has_intent = true,
        agent_perceived_intent = "Explain the refund policy", actual_user_intent = "Explain the refund policy",
        correct_intent_detected = acceptable, intent_resolved = acceptable, resolution_score = score
      }),
      QualityCriterion.RelevanceTruthAndCompleteness => JsonSerializer.Serialize(new
      {
        relevance = score, relevanceReasoning = "Scripted relevance.", relevanceReasons = Array.Empty<string>(),
        truth = score, truthReasoning = "Scripted truth.", truthReasons = Array.Empty<string>(),
        completeness = score, completenessReasoning = "Scripted completeness.", completenessReasons = Array.Empty<string>()
      }),
      _ => $"<S1>Scripted numeric judgment.</S1><S2>{score}</S2>"
    };
  }

  private sealed class ScriptedJudge(string response) : IChatClient
  {
    public int Calls { get; private set; }
    public ChatMessage[] Messages { get; private set; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
      ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      Calls++;
      Messages = messages.ToArray();
      return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, response)));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
      ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
  }
}
