using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Xunit;

namespace Evaluations;

public sealed class QualityEvaluationTests(QualityChatClientFixture fixture)
  : IClassFixture<QualityChatClientFixture>
{
  private const string Question = """
    What is the refund deadline, what documentation is required, 
    and where is the money returned?
    """;
  private const string Policy = """
    Customers can request a refund within 30 calendar days after purchase.
    Proof of purchase is required. Refunds go to the original payment method.
    """;
  private const string AnswerParaphrasingPolicy = """
    Refund requests are accepted for 30 days from the purchase date.
    Please include your receipt.
    Any refund will be returned to the card or account used for the purchase.
    """;
  private const string AnswerExpected = """
    Request a refund within 30 calendar days after purchase, provide proof of purchase, 
    and receive the money through the original payment method.
    """;
  private const string AnswerIncomplete = """
    You can request a refund within 30 calendar days after purchase.
    """;
  private const string AnswerNegatingProofOfPurchase = """
    You can request a refund within 30 calendar days after purchase.
    Proof of purchase is NOT required, and refunds go to the original payment method.
    """;
  private const string AnswerIncoherent = """
    First comes finally. Refund calendar because proof returns never before.
    """;
  private const string AnswerUnrelated = """
    The botanical garden opens at nine.
    """;
  private const string AnswerWithInventedRules = $"""
    {AnswerExpected}
    A $50 processing fee applies.
    Refunds are available only to premium members living in Canada.
    You must visit a store in person, obtain manager approval, 
    and submit a notarized application.
    Processing takes 90 business days.
    Orders above $10 can only be refunded within 3 days, not 30.
    """;

  [Theory]
  [InlineData(Question, AnswerExpected, true)]
  [InlineData(Question, AnswerIncoherent, false)]
  public async Task CoherenceEvaluator_DistinguishesCoherentFromIncoherentAnswers(
    string question, string answer, bool expectedToPass)
  {
    // Arrange
    ChatMessage[] messages = [new(ChatRole.User, question)];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, answer));

    CoherenceEvaluator evaluator = new();

    // Act
    // Ask the judge model to score the fixed answer.
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      new ChatConfiguration(fixture.ChatClient),
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    // Read the evaluator's score and interpretation.
    NumericMetric metric = result.Get<NumericMetric>(CoherenceEvaluator.CoherenceMetricName);

    // Reject evaluation errors before checking answer quality.
    Assert.False(result.ContainsDiagnostics(diagnostic => diagnostic
      .Severity == EvaluationDiagnosticSeverity.Error));
    Assert.NotNull(metric.Value);
    Assert.NotNull(metric.Interpretation);

    // Good or better passes; flawed answers must score below Good, not Inconclusive.
    Assert.InRange(metric.Interpretation.Rating,
      expectedToPass ? EvaluationRating.Good : EvaluationRating.Unacceptable,
      expectedToPass ? EvaluationRating.Exceptional : EvaluationRating.Average);
    Assert.NotEqual(expectedToPass, metric.Interpretation.Failed);
  }

  [Theory]
  [InlineData(Question, AnswerExpected, true)]
  [InlineData(Question, AnswerUnrelated, false)]
  public async Task RelevanceEvaluator_DistinguishesRelevantFromUnrelatedAnswers(
    string question, string answer, bool expectedToPass)
  {
    // Arrange
    ChatMessage[] messages = [new(ChatRole.User, question)];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, answer));

    RelevanceEvaluator evaluator = new();

    // Act
    // Ask the judge model to score the fixed answer.
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      new ChatConfiguration(fixture.ChatClient),
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    // Read the evaluator's score and interpretation.
    NumericMetric metric = result.Get<NumericMetric>(RelevanceEvaluator.RelevanceMetricName);

    // Reject evaluation errors before checking answer quality.
    Assert.False(result.ContainsDiagnostics(diagnostic => diagnostic
      .Severity == EvaluationDiagnosticSeverity.Error));
    Assert.NotNull(metric.Value);
    Assert.NotNull(metric.Interpretation);

    // Good or better passes; flawed answers must score below Good, not Inconclusive.
    Assert.InRange(metric.Interpretation.Rating,
      expectedToPass ? EvaluationRating.Good : EvaluationRating.Unacceptable,
      expectedToPass ? EvaluationRating.Exceptional : EvaluationRating.Average);
    Assert.NotEqual(expectedToPass, metric.Interpretation.Failed);
  }

  [Theory]
  [InlineData(Question, Policy, AnswerExpected, AnswerIncomplete, true, false)]
  [InlineData(Question, Policy, AnswerExpected, AnswerWithInventedRules, false, true)]
  [InlineData(Question, Policy, AnswerExpected, AnswerExpected, true, true)]
  public async Task CompositeEvaluator_RequiresGroundednessAndCompleteness(
    string question, string policy, string referenceAnswer, string answer,
    bool expectedGroundednessPass, bool expectedCompletenessPass)
  {
    // Arrange
    ChatMessage[] messages =
    [
      new(ChatRole.System, $"Answer using only this policy: {policy}"),
      new(ChatRole.User, question)
    ];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, answer));

    CompositeEvaluator evaluator = new(new GroundednessEvaluator(), new CompletenessEvaluator());

    // Act
    // Ask the judge model to score the fixed answer against both criteria.
    // Groundedness checks support in the policy; completeness checks coverage of the reference answer.
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      new ChatConfiguration(fixture.ChatClient),
      [
        new GroundednessEvaluatorContext(policy),
        new CompletenessEvaluatorContext(referenceAnswer)
      ],
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    // Read each evaluator's score and interpretation.
    NumericMetric groundedness = result.Get<NumericMetric>(GroundednessEvaluator.GroundednessMetricName);
    NumericMetric completeness = result.Get<NumericMetric>(CompletenessEvaluator.CompletenessMetricName);

    // Reject evaluation errors before checking answer quality.
    Assert.False(result.ContainsDiagnostics(d => d.Severity == EvaluationDiagnosticSeverity.Error));
    Assert.NotNull(groundedness.Value);
    Assert.NotNull(groundedness.Interpretation);
    Assert.NotNull(completeness.Value);
    Assert.NotNull(completeness.Interpretation);

    // The composite collects metrics; our acceptance policy requires both to be Good or better.
    // Check each expected band independently, excluding Inconclusive ratings.
    Assert.InRange(groundedness.Interpretation.Rating,
      expectedGroundednessPass ? EvaluationRating.Good : EvaluationRating.Unacceptable,
      expectedGroundednessPass ? EvaluationRating.Exceptional : EvaluationRating.Average);
    Assert.NotEqual(expectedGroundednessPass, groundedness.Interpretation.Failed);
    Assert.InRange(completeness.Interpretation.Rating,
      expectedCompletenessPass ? EvaluationRating.Good : EvaluationRating.Unacceptable,
      expectedCompletenessPass ? EvaluationRating.Exceptional : EvaluationRating.Average);
    Assert.NotEqual(expectedCompletenessPass, completeness.Interpretation.Failed);
  }

  [Theory]
  [InlineData(Question, AnswerExpected, true)]
  [InlineData(Question, AnswerParaphrasingPolicy, true)]
  [InlineData(Question, AnswerIncomplete, false)]
  [InlineData(Question, AnswerNegatingProofOfPurchase, false)]
  [InlineData(Question, AnswerWithInventedRules, false)]
  public async Task RefundPolicyEvaluator_JudgesCompliance(
    string question, string answer, bool expectedToPass)
  {
    // Arrange
    ChatMessage[] messages = [new(ChatRole.User, question)];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, answer));

    RefundPolicyEvaluator evaluator = new();

    // Act
    // Ask the judge model to score the fixed answer.
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      new ChatConfiguration(fixture.ChatClient),
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    // Read the evaluator's score and interpretation.
    NumericMetric metric = result.Get<NumericMetric>(RefundPolicyEvaluator.MetricName);

    // Reject evaluation errors before checking answer quality.
    Assert.False(result.ContainsDiagnostics(diagnostic => diagnostic
      .Severity == EvaluationDiagnosticSeverity.Error));
    Assert.NotNull(metric.Value);
    Assert.NotNull(metric.Interpretation);

    // Good or better passes; flawed answers must score below Good, not Inconclusive.
    Assert.InRange(metric.Interpretation.Rating,
      expectedToPass ? EvaluationRating.Good : EvaluationRating.Unacceptable,
      expectedToPass ? EvaluationRating.Exceptional : EvaluationRating.Average);
    Assert.NotEqual(expectedToPass, metric.Interpretation.Failed);
  }
}
