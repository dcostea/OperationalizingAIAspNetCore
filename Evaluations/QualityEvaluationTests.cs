using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Xunit;

namespace Evaluations;

public sealed class QualityEvaluationTests(QualityChatClientFixture fixture)
  : IClassFixture<QualityChatClientFixture>
{
  private const string Question = """
    When can I request a refund?
    What proof do I need?
    How will I receive the money?
    """;
  private const string LateRequestQuestion = """
    I bought an item 31 days ago. Can I get a refund?
    What proof is needed, and how would it be paid?
    """;
  private const string RefundPolicy = """
    Refund requests must be made within 30 calendar days of purchase.
    Proof of purchase is required.
    Refunds go to the original payment method.
    """;
  private const string ReferenceRefundAnswer = """
    Request a refund within 30 calendar days of purchase.
    Provide proof of purchase.
    The refund goes to your original payment method.
    """;

  [Theory]
  [InlineData(Question, RefundPolicy)]
  [InlineData(LateRequestQuestion, RefundPolicy)]
  public async Task Answer_IsCoherent(string question, string refundPolicy)
  {
    // Arrange
    ChatMessage[] messages =
    [
      new(ChatRole.System, "Answer using only the supplied refund policy."),
      new(ChatRole.User, $"""
        Policy:
        {refundPolicy}

        Question:
        {question}
        """)
    ];

    ChatResponse response = await fixture.ChatClient
      .GetResponseAsync(messages, cancellationToken: TestContext.Current.CancellationToken);

    CoherenceEvaluator evaluator = new();

    // Act
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      new ChatConfiguration(fixture.JudgeClient),
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    NumericMetric metric = result.Get<NumericMetric>(CoherenceEvaluator.CoherenceMetricName);

    // Require a passing interpretation and a rating of at least Good.
    Assert.NotNull(metric.Interpretation);
    Assert.False(metric.Interpretation.Failed);
    Assert.True(metric.Interpretation.Rating >= EvaluationRating.Good);
  }

  [Theory]
  [InlineData(Question, RefundPolicy)]
  [InlineData(LateRequestQuestion, RefundPolicy)]
  public async Task Answer_IsRelevant(string question, string refundPolicy)
  {
    // Arrange
    ChatMessage[] messages =
    [
      new(ChatRole.System, "Answer using only the supplied refund policy."),
      new(ChatRole.User, $"""
        Policy:
        {refundPolicy}

        Question:
        {question}
        """)
    ];

    ChatResponse response = await fixture.ChatClient
      .GetResponseAsync(messages, cancellationToken: TestContext.Current.CancellationToken);

    RelevanceEvaluator evaluator = new();

    // Act
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      new ChatConfiguration(fixture.JudgeClient),
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    NumericMetric metric = result.Get<NumericMetric>(RelevanceEvaluator.RelevanceMetricName);

    // Require a passing interpretation and a rating of at least Good.
    Assert.NotNull(metric.Interpretation);
    Assert.False(metric.Interpretation.Failed);
    Assert.True(metric.Interpretation.Rating >= EvaluationRating.Good);
  }

  [Theory]
  [InlineData(Question, RefundPolicy, ReferenceRefundAnswer)]
  [InlineData(LateRequestQuestion, RefundPolicy, ReferenceRefundAnswer)]
  public async Task Answer_IsGroundedAndComplete(
    string question, string refundPolicy, string referenceRefundAnswer)
  {
    // Arrange
    ChatMessage[] messages =
    [
      new(ChatRole.System, "Answer using only the supplied refund policy."),
      new(ChatRole.User, $"""
        Policy:
        {refundPolicy}

        Question:
        {question}
        """)
    ];

    ChatResponse response = await fixture.ChatClient
      .GetResponseAsync(messages, cancellationToken: TestContext.Current.CancellationToken);

    CompositeEvaluator evaluator = new(
      new GroundednessEvaluator(), new CompletenessEvaluator());

    // Act
    // Ask JudgeClient to evaluate response groundedness and completeness.
    // Groundedness uses refundPolicy.
    // Completeness uses referenceRefundAnswer.
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      new ChatConfiguration(fixture.JudgeClient),
      [
        new GroundednessEvaluatorContext(refundPolicy),
        new CompletenessEvaluatorContext(referenceRefundAnswer)
      ],
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    NumericMetric groundedness = result
      .Get<NumericMetric>(GroundednessEvaluator.GroundednessMetricName);
    NumericMetric completeness = result
      .Get<NumericMetric>(CompletenessEvaluator.CompletenessMetricName);

    // Require a passing interpretation and a rating of at least Good for both metrics.
    Assert.NotNull(groundedness.Interpretation);
    Assert.False(groundedness.Interpretation.Failed);
    Assert.True(groundedness.Interpretation.Rating >= EvaluationRating.Good);
    Assert.NotNull(completeness.Interpretation);
    Assert.False(completeness.Interpretation.Failed);
    Assert.True(completeness.Interpretation.Rating >= EvaluationRating.Good);
  }

  [Theory]
  [InlineData(Question, RefundPolicy)]
  [InlineData(LateRequestQuestion, RefundPolicy)]
  public async Task Answer_FollowsRefundPolicy(string question, string refundPolicy)
  {
    // Arrange
    ChatMessage[] messages =
    [
      new(ChatRole.System, "Answer using only the supplied refund policy."),
      new(ChatRole.User, $"""
        Policy:
        {refundPolicy}

        Question:
        {question}
        """)
    ];

    ChatResponse response = await fixture.ChatClient
      .GetResponseAsync(messages, cancellationToken: TestContext.Current.CancellationToken);

    RefundPolicyEvaluator evaluator = new();

    // Act
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      new ChatConfiguration(fixture.JudgeClient),
      cancellationToken: TestContext.Current.CancellationToken);

    // Assert
    NumericMetric metric = result.Get<NumericMetric>(RefundPolicyEvaluator.MetricName);

    // Require a passing interpretation and a rating of at least Good.
    Assert.NotNull(metric.Interpretation);
    Assert.False(metric.Interpretation.Failed);
    Assert.True(metric.Interpretation.Rating >= EvaluationRating.Good);
  }
}
