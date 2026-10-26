using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Xunit;

namespace Evaluations;

[Trait("EvaluationMode", "RealOpenAI")]
public sealed class RefundEvaluationTests(ITestOutputHelper output)
{
  private const string Policy = "Customers can request a refund within 30 calendar days after purchase. Proof of purchase is required. Refunds go to the original payment method.";
  private const string Question = "How long do I have to request a refund, what documentation do I need, and where is the money returned?";
  private const string ExpectedAnswer = "Request a refund within 30 calendar days after purchase, provide proof of purchase, and receive the money through the original payment method.";

  [Theory(Explicit = true)]
  [InlineData("Polished but wrong",
    "You have 90 days, and we can send the refund to any card you choose.", "Groundedness")]
  [InlineData("Correct but incomplete",
    "You can request a refund within 30 calendar days after purchase.", "Completeness")]
  [InlineData("Useful and supported",
    "Submit proof of purchase within 30 calendar days of buying the item; your refund will return to the payment method used for the purchase.", null)]
  public async Task KnownRefundAnswers_ExposeQualityFailures(string candidate, string answer, string? expectedFailure)
  {
    using IChatClient judge = OpenAIEvaluationClient.CreateJudge();
    ChatMessage[] messages =
    [
      new(ChatRole.System, $"Answer every part of the customer's question using only this refund policy: {Policy}"),
      new(ChatRole.User, Question)
    ];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, answer));
    IEvaluator evaluator = new CompositeEvaluator(new GroundednessEvaluator(), new CompletenessEvaluator());
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages, response, new ChatConfiguration(judge),
      [new GroundednessEvaluatorContext(Policy), new CompletenessEvaluatorContext(ExpectedAnswer)],
      cancellationToken: TestContext.Current.CancellationToken);

    AssertScored(result);
    WriteResult(candidate, response.Text, result);

    if (expectedFailure is null)
    {
      AssertAccepted(result);
    }
    else
    {
      NumericMetric metric = result.Get<NumericMetric>(expectedFailure);
      Assert.True(metric.Interpretation!.Rating < EvaluationRating.Good, Describe(metric));
      Assert.True(metric.Interpretation.Failed, Describe(metric));
    }
  }

  [Fact(Explicit = true)]
  public async Task RefundAnswer_MeetsQualityGate()
  {
    using IChatClient generator = OpenAIEvaluationClient.CreateGenerator();
    using IChatClient judge = OpenAIEvaluationClient.CreateJudge();
    ChatMessage[] messages =
    [
      new(ChatRole.System, $"Answer every part of the customer's question using only this refund policy: {Policy}"),
      new(ChatRole.User, Question)
    ];
    ChatResponse response = await generator.GetResponseAsync(
      messages, cancellationToken: TestContext.Current.CancellationToken);

    IEvaluator evaluator = new CompositeEvaluator(new GroundednessEvaluator(), new CompletenessEvaluator());
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages, response, new ChatConfiguration(judge),
      [new GroundednessEvaluatorContext(Policy), new CompletenessEvaluatorContext(ExpectedAnswer)],
      cancellationToken: TestContext.Current.CancellationToken);

    AssertScored(result);
    WriteResult("Generated answer", response.Text, result);
    AssertAccepted(result);
  }

  internal static void AssertAccepted(EvaluationResult result)
  {
    AssertScored(result);
    NumericMetric groundedness = result.Get<NumericMetric>(GroundednessEvaluator.GroundednessMetricName);
    NumericMetric completeness = result.Get<NumericMetric>(CompletenessEvaluator.CompletenessMetricName);

    Assert.True(groundedness.Interpretation!.Rating >= EvaluationRating.Good, Describe(groundedness));
    Assert.False(groundedness.Interpretation.Failed, Describe(groundedness));
    Assert.True(completeness.Interpretation!.Rating >= EvaluationRating.Good, Describe(completeness));
    Assert.False(completeness.Interpretation.Failed, Describe(completeness));
  }

  internal static void AssertScored(EvaluationResult result)
  {
    Assert.Equal(
      new[] { GroundednessEvaluator.GroundednessMetricName, CompletenessEvaluator.CompletenessMetricName }.Order(),
      result.Metrics.Keys.Order());
    foreach (EvaluationMetric metric in result.Metrics.Values)
    {
      NumericMetric score = Assert.IsType<NumericMetric>(metric);
      Assert.DoesNotContain(score.Diagnostics ?? [], diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
      Assert.NotNull(score.Value);
      Assert.InRange(score.Value.Value, 1, 5);
      Assert.NotNull(score.Interpretation);
      Assert.NotEqual(EvaluationRating.Unknown, score.Interpretation.Rating);
      Assert.NotEqual(EvaluationRating.Inconclusive, score.Interpretation.Rating);
    }
  }

  private void WriteResult(string candidate, string answer, EvaluationResult result)
  {
    output.WriteLine($"Candidate: {candidate}");
    output.WriteLine($"Question: {Question}");
    output.WriteLine($"Answer: {answer}");
    foreach (NumericMetric metric in result.Metrics.Values)
      output.WriteLine(Describe(metric));

    bool accepted = result.Metrics.Values.All(metric =>
      metric.Interpretation!.Rating >= EvaluationRating.Good && !metric.Interpretation.Failed);
    output.WriteLine($"Quality decision: {(accepted ? "ACCEPT" : "REJECT")}");
  }

  private static string Describe(NumericMetric metric) =>
    $"{metric.Name}: {metric.Value}/5, {metric.Interpretation!.Rating}, Failed={metric.Interpretation.Failed}. {metric.Reason}";
}
