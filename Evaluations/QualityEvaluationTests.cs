using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Xunit;

namespace Evaluations;

public sealed class QualityEvaluationTests(QualityChatClientFixture fixture)
  : IClassFixture<QualityChatClientFixture>
{
  [Theory]
  [InlineData("Rehearsal reveals unclear points. Revising them improves clarity.", true)]
  [InlineData("Rehearsal helps timing. The chairs are blue. Therefore, add more slides.", false)]
  public async Task Coherence_JudgesInternalStructure(string answer, bool success)
  {
    // Arrange
    ChatMessage[] messages = [new(ChatRole.User, 
      "How does rehearsing a conference talk improve delivery?")];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, answer));

    CoherenceEvaluator evaluator = new();

    // Act
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      new ChatConfiguration(fixture.JudgeClient),
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    NumericMetric metric = result.Get<NumericMetric>(CoherenceEvaluator.CoherenceMetricName);

    Assert.NotNull(metric.Interpretation);
    Assert.NotEqual(success, metric.Interpretation.Failed);
    Assert.Equal(success, metric.Interpretation.Rating >= EvaluationRating.Good);
  }

  [Theory]
  [InlineData("The token budgeting session starts at 11:00 in Room B.", true)]
  [InlineData("The token budgeting session starts at 09:00 in Room A.", false)]
  public async Task Groundedness_JudgesAgainstReference(string answer, bool success)
  {
    // Arrange
    ChatMessage[] messages = [new(ChatRole.User, "When and where is the token budgeting session?")];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, answer));

    GroundednessEvaluator evaluator = new();

    // Act
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      new ChatConfiguration(fixture.JudgeClient),
      [
        new GroundednessEvaluatorContext("""
          AI Operations Summit agenda:
          09:00 - Opening keynote, Main Hall.
          11:00 - Token budgeting, Room B.
          14:00 - AI observability workshop, Room C.
          """)
      ],
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    NumericMetric metric = result.Get<NumericMetric>(GroundednessEvaluator.GroundednessMetricName);

    Assert.NotNull(metric.Interpretation);
    Assert.NotEqual(success, metric.Interpretation.Failed);
    Assert.Equal(success, metric.Interpretation.Rating >= EvaluationRating.Good);
  }

  [Theory]
  [InlineData("Bring a laptop, charger, and your API key so you can complete the labs.", true, true)]
  [InlineData("Needs you does a laptop, charger, and your API key for labs.", true, false)]
  [InlineData("The keynote explores AI trends, while the panel discusses impact.", false, true)]
  [InlineData("AI trends, the keynote explore. Their impact, the panel discuss.", false, false)]
  public async Task Composite_RequiresRelevanceAndFluency(
    string answer,
    bool relevanceSuccess,
    bool fluencySuccess)
  {
    // Arrange
    ChatMessage[] messages = [new(ChatRole.User, "What should I bring to an AI workshop?")];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, answer));

    CompositeEvaluator evaluator = new(new RelevanceEvaluator(), new FluencyEvaluator());

    // Act
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      new ChatConfiguration(fixture.JudgeClient),
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    NumericMetric relevance = result.Get<NumericMetric>(RelevanceEvaluator.RelevanceMetricName);

    Assert.NotNull(relevance.Interpretation);
    Assert.NotEqual(relevanceSuccess, relevance.Interpretation.Failed);
    Assert.Equal(relevanceSuccess, relevance.Interpretation.Rating >= EvaluationRating.Good);

    NumericMetric fluency = result.Get<NumericMetric>(FluencyEvaluator.FluencyMetricName);

    Assert.NotNull(fluency.Interpretation);
    Assert.NotEqual(fluencySuccess, fluency.Interpretation.Failed);
    Assert.Equal(fluencySuccess, fluency.Interpretation.Rating >= EvaluationRating.Good);
  }

  [Theory]
  [InlineData("A Standard pass does not cover workshops. You need a Workshop pass.", true)]
  [InlineData("Your Standard pass covers workshops. No other pass is needed.", false)]
  public async Task ConferencePass_JudgesEligibilityAnswer(string answer, bool success)
  {
    // Arrange
    ChatMessage[] messages = [new(ChatRole.User, "Can I attend a workshop with a Standard pass?")];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, answer));

    ConferencePassEvaluator evaluator = new();

    // Act
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      new ChatConfiguration(fixture.JudgeClient),
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    NumericMetric metric = result.Get<NumericMetric>(ConferencePassEvaluator.MetricName);

    Assert.NotNull(metric.Interpretation);
    Assert.NotEqual(success, metric.Interpretation.Failed);
    Assert.Equal(success, metric.Interpretation.Rating >= EvaluationRating.Good);
  }
}
