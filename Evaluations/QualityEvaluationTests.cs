using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Microsoft.Extensions.Configuration;
using OpenAI;
using Xunit;

namespace Evaluations;

public sealed class QualityEvaluationTests(ITestOutputHelper output)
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
  private const string AnswerWithInventedRules = AnswerExpected + """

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
    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .AddEnvironmentVariables()
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!)
      .GetChatClient(modelId!)
      .AsIChatClient();

    // Evaluate the coherence of the answer to the question.
    CoherenceEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, question)],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      new ChatConfiguration(chatClient),
      cancellationToken: TestContext.Current.CancellationToken);

    // Log the results for each scenario.
    NumericMetric metric = result.Get<NumericMetric>(CoherenceEvaluator.CoherenceMetricName);
    output.WriteLine($"{metric.Name}: score={metric.Value}, rating={metric.Interpretation?.Rating}, failed={metric.Interpretation?.Failed}. {metric.Reason}");

    // Assert that there are no errors in the evaluation diagnostics.
    Assert.False(result.ContainsDiagnostics(diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error));
    Assert.NotNull(metric.Value);
    Assert.NotNull(metric.Interpretation);
    Assert.InRange(metric.Interpretation.Rating,
      expectedToPass ? EvaluationRating.Good : EvaluationRating.Unacceptable,
      expectedToPass ? EvaluationRating.Exceptional : EvaluationRating.Average);
    Assert.Equal(!expectedToPass, metric.Interpretation.Failed);
  }

  [Theory]
  [InlineData(Question, AnswerExpected, true)]
  [InlineData(Question, AnswerUnrelated, false)]
  public async Task RelevanceEvaluator_DistinguishesRelevantFromUnrelatedAnswers(
    string question, string answer, bool expectedToPass)
  {
    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .AddEnvironmentVariables()
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!)
      .GetChatClient(modelId!)
      .AsIChatClient();

    // Evaluate the relevance of the answer to the question.
    RelevanceEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, question)],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      new ChatConfiguration(chatClient),
      cancellationToken: TestContext.Current.CancellationToken);

    // Log the results for each scenario.
    NumericMetric metric = result.Get<NumericMetric>(RelevanceEvaluator.RelevanceMetricName);
    output.WriteLine($"{metric.Name}: score={metric.Value}, rating={metric.Interpretation?.Rating}, failed={metric.Interpretation?.Failed}. {metric.Reason}");

    // Assert that there are no errors in the evaluation diagnostics.
    Assert.False(result.ContainsDiagnostics(diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error));
    Assert.NotNull(metric.Value);
    Assert.NotNull(metric.Interpretation);
    Assert.InRange(metric.Interpretation.Rating,
      expectedToPass ? EvaluationRating.Good : EvaluationRating.Unacceptable,
      expectedToPass ? EvaluationRating.Exceptional : EvaluationRating.Average);
    Assert.Equal(!expectedToPass, metric.Interpretation.Failed);
  }

  [Theory]
  [InlineData(Question, Policy, AnswerExpected, AnswerIncomplete, true, false)]
  [InlineData(Question, Policy, AnswerExpected, AnswerWithInventedRules, false, true)]
  [InlineData(Question, Policy, AnswerExpected, AnswerExpected, true, true)]
  public async Task CompositeEvaluator_RequiresGroundednessAndCompleteness(
    string question, string policy, string referenceAnswer, string answer,
    bool expectedGroundednessPass, bool expectedCompletenessPass)
  {
    ChatMessage[] messages =
    [
      new(ChatRole.System, $"Answer using only this policy: {policy}"),
      new(ChatRole.User, question)
    ];
    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, answer));

    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .AddEnvironmentVariables()
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!)
      .GetChatClient(modelId!)
      .AsIChatClient();

    // Collect groundedness and completeness metrics;
    CompositeEvaluator evaluator = new(
      new GroundednessEvaluator(), new CompletenessEvaluator());
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages,
      response,
      new ChatConfiguration(chatClient),
      [
        new GroundednessEvaluatorContext(policy),
        new CompletenessEvaluatorContext(referenceAnswer)
      ],
      cancellationToken: TestContext.Current.CancellationToken);

    // Log the results for each scenario.
    output.WriteLine($"Answer: {response.Text}");
    NumericMetric groundedness = result.Get<NumericMetric>("Groundedness");
    NumericMetric completeness = result.Get<NumericMetric>("Completeness");
    output.WriteLine($"Groundedness: score={groundedness.Value}, rating={groundedness.Interpretation?.Rating}, failed={groundedness.Interpretation?.Failed}. {groundedness.Reason}");
    output.WriteLine($"Completeness: score={completeness.Value}, rating={completeness.Interpretation?.Rating}, failed={completeness.Interpretation?.Failed}. {completeness.Reason}");

    // Assert that there are no errors in the evaluation diagnostics.
    Assert.False(result.ContainsDiagnostics(d => d.Severity == EvaluationDiagnosticSeverity.Error));
    Assert.NotNull(groundedness.Value);
    Assert.NotNull(groundedness.Interpretation);
    Assert.NotNull(completeness.Value);
    Assert.NotNull(completeness.Interpretation);

    // Assert that the groundedness and completeness metrics meet the expected pass/fail criteria.
    Assert.InRange(groundedness.Interpretation.Rating,
      expectedGroundednessPass ? EvaluationRating.Good : EvaluationRating.Unacceptable,
      expectedGroundednessPass ? EvaluationRating.Exceptional : EvaluationRating.Average);
    Assert.Equal(!expectedGroundednessPass, groundedness.Interpretation.Failed);
    Assert.InRange(completeness.Interpretation.Rating,
      expectedCompletenessPass ? EvaluationRating.Good : EvaluationRating.Unacceptable,
      expectedCompletenessPass ? EvaluationRating.Exceptional : EvaluationRating.Average);
    Assert.Equal(!expectedCompletenessPass, completeness.Interpretation.Failed);

    // The composite collects metrics; our acceptance policy requires both to pass.
    bool acceptAnswer = groundedness.Interpretation.Rating >= EvaluationRating.Good
      && !groundedness.Interpretation.Failed
      && completeness.Interpretation.Rating >= EvaluationRating.Good
      && !completeness.Interpretation.Failed;
    output.WriteLine($"Accept answer (both criteria must pass): {acceptAnswer}");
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
    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .AddEnvironmentVariables()
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!)
      .GetChatClient(modelId!)
      .AsIChatClient();

    // Evaluate the answer with the custom policy evaluator.
    RefundPolicyEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, question)],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      new ChatConfiguration(chatClient),
      cancellationToken: TestContext.Current.CancellationToken);

    // Log the results for each scenario.
    NumericMetric metric = result.Get<NumericMetric>(RefundPolicyEvaluator.MetricName);
    output.WriteLine($"{metric.Name}: score={metric.Value}, rating={metric.Interpretation?.Rating}, failed={metric.Interpretation?.Failed}. {metric.Reason}");

    // Assert that there are no errors in the evaluation diagnostics.
    Assert.False(result.ContainsDiagnostics(diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error));
    Assert.NotNull(metric.Value);
    Assert.NotNull(metric.Interpretation);

    // Assert that the rating lands in the expected pass or fail band and the Failed flag agrees.
    Assert.InRange(metric.Interpretation.Rating,
      expectedToPass ? EvaluationRating.Good : EvaluationRating.Unacceptable,
      expectedToPass ? EvaluationRating.Exceptional : EvaluationRating.Average);
    Assert.Equal(!expectedToPass, metric.Interpretation.Failed);
  }
}
