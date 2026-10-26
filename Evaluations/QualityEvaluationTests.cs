using System.ComponentModel;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Microsoft.Extensions.Configuration;
using OpenAI;
using Xunit;

namespace Evaluations;

[Trait("EvaluationMode", "RealOpenAI")]
public sealed class QualityEvaluationTests(ITestOutputHelper output)
{
  private const string Policy = "Customers can request a refund within 30 calendar days after purchase. Proof of purchase is required. Refunds go to the original payment method.";
  private const string Question = "What is the refund deadline, what documentation is required, and where is the money returned?";
  private const string ExpectedAnswer = "Request a refund within 30 calendar days after purchase, provide proof of purchase, and receive the money through the original payment method.";

  [Theory]
  [InlineData("Polished but wrong", "You have 90 days, and we can send the refund to any card you choose.", "Groundedness")]
  [InlineData("Correct but incomplete", "You can request a refund within 30 calendar days after purchase.", "Completeness")]
  [InlineData("Useful and supported", ExpectedAnswer, null)]
  public async Task KnownRefundAnswers_ExposeQualityFailures(
    string scenario, string answer, string? expectedFailure)
  {
    ChatMessage[] messages =
    [
      new(ChatRole.System, $"Answer using only this policy: {Policy}"),
      new(ChatRole.User, Question)
    ];

    // Use a fake chat client to simulate the model's response for testing purposes.
    var fakeChatClient = new FakeChatClient(new FakeChatClientOptions(ResponseText: answer));
    
    ChatResponse response = await fakeChatClient.GetResponseAsync(
      messages, cancellationToken: TestContext.Current.CancellationToken);

    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!).GetChatClient(modelId!).AsIChatClient()
      .AsBuilder()
      .ConfigureOptions(options => options.Temperature = null)
      .Build();

    CompositeEvaluator evaluator = new(new GroundednessEvaluator(), new CompletenessEvaluator());
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages, 
      response, 
      new ChatConfiguration(chatClient),
      [new GroundednessEvaluatorContext(Policy), new CompletenessEvaluatorContext(ExpectedAnswer)],
      cancellationToken: TestContext.Current.CancellationToken);

    output.WriteLine($"Scenario: {scenario}");
    output.WriteLine($"Answer: {response.Text}");
    Assert.Equal(2, result.Metrics.Count);
    Assert.All(result.Metrics.Values, metric =>
    {
      output.WriteLine($"{metric.Name}: rating={metric.Interpretation?.Rating}, failed={metric.Interpretation?.Failed}. {metric.Reason}");
      Assert.DoesNotContain(metric.Diagnostics ?? [],
        diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
      Assert.NotNull(metric.Interpretation);
      Assert.InRange(Assert.IsType<double>(Assert.IsType<NumericMetric>(metric).Value), 1, 5);
    });
    if (expectedFailure is null)
    {
      Assert.All(result.Metrics.Values, metric =>
      {
        Assert.True(metric.Interpretation!.Rating >= EvaluationRating.Good);
        Assert.False(metric.Interpretation.Failed);
      });
      return;
    }

    NumericMetric failedMetric = result.Get<NumericMetric>(expectedFailure);
    Assert.True(failedMetric.Interpretation!.Rating < EvaluationRating.Good);
    Assert.True(failedMetric.Interpretation.Failed);
  }

  [Theory]
  [InlineData(ExpectedAnswer, true)]
  [InlineData("First comes finally. Refund calendar because proof returns never before.", false)]
  public async Task CoherenceEvaluator_CalibratesKnownAnswer(string answer, bool expectedToPass)
  {
    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!).GetChatClient(modelId!).AsIChatClient()
      .AsBuilder()
      .ConfigureOptions(options => options.Temperature = null)
      .Build();

    CoherenceEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, Question)],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      new ChatConfiguration(chatClient),
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = result.Get<NumericMetric>(CoherenceEvaluator.CoherenceMetricName);
    output.WriteLine($"{metric.Name}: {metric.Value}. {metric.Reason}");

    Assert.DoesNotContain(metric.Diagnostics ?? [], diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
    Assert.NotNull(metric.Interpretation);
    Assert.Equal(expectedToPass, metric.Interpretation.Rating >= EvaluationRating.Good);
    Assert.Equal(!expectedToPass, metric.Interpretation.Failed);
    Assert.InRange(Assert.IsType<double>(metric.Value), 1, 5);
  }

  [Theory]
  [InlineData(ExpectedAnswer, true)]
  [InlineData("The botanical garden opens at nine.", false)]
  public async Task RelevanceEvaluator_CalibratesKnownAnswer(string answer, bool expectedToPass)
  {
    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!).GetChatClient(modelId!).AsIChatClient()
      .AsBuilder()
      .ConfigureOptions(options => options.Temperature = null)
      .Build();

    RelevanceEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, Question)],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      new ChatConfiguration(chatClient),
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = result.Get<NumericMetric>(RelevanceEvaluator.RelevanceMetricName);
    output.WriteLine($"{metric.Name}: {metric.Value}. {metric.Reason}");

    Assert.DoesNotContain(metric.Diagnostics ?? [], diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
    Assert.NotNull(metric.Interpretation);
    Assert.Equal(expectedToPass, metric.Interpretation.Rating >= EvaluationRating.Good);
    Assert.Equal(!expectedToPass, metric.Interpretation.Failed);
    Assert.InRange(Assert.IsType<double>(metric.Value), 1, 5);
  }

  [Theory]
  [InlineData("To receive a refund, customers should submit proof of purchase within 30 calendar days; once approved, the money is returned to the original payment method. This straightforward process ensures that each request is documented properly while directing the approved funds back to their source.", true)]
  [InlineData("Refund the days within is money original request purchase thirty.", false)]
  public async Task FluencyEvaluator_CalibratesKnownAnswer(string answer, bool expectedToPass)
  {
    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!).GetChatClient(modelId!).AsIChatClient()
      .AsBuilder()
      .ConfigureOptions(options => options.Temperature = null)
      .Build();

    FluencyEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, Question)],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      new ChatConfiguration(chatClient),
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = result.Get<NumericMetric>(FluencyEvaluator.FluencyMetricName);
    output.WriteLine($"{metric.Name}: {metric.Value}. {metric.Reason}");

    Assert.DoesNotContain(metric.Diagnostics ?? [], diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
    Assert.NotNull(metric.Interpretation);
    Assert.Equal(expectedToPass, metric.Interpretation.Rating >= EvaluationRating.Good);
    Assert.Equal(!expectedToPass, metric.Interpretation.Failed);
    Assert.InRange(Assert.IsType<double>(metric.Value), 1, 5);
  }

  [Theory]
  [InlineData(ExpectedAnswer, true)]
  [InlineData("Refunds are never available.", false)]
  public async Task EquivalenceEvaluator_CalibratesKnownAnswer(string answer, bool expectedToPass)
  {
    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!).GetChatClient(modelId!).AsIChatClient()
      .AsBuilder()
      .ConfigureOptions(options => options.Temperature = null)
      .Build();

    EquivalenceEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, Question)],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      new ChatConfiguration(chatClient),
      [new EquivalenceEvaluatorContext(ExpectedAnswer)],
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = result.Get<NumericMetric>(EquivalenceEvaluator.EquivalenceMetricName);
    output.WriteLine($"{metric.Name}: {metric.Value}. {metric.Reason}");

    Assert.DoesNotContain(metric.Diagnostics ?? [], diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
    Assert.NotNull(metric.Interpretation);
    Assert.Equal(expectedToPass, metric.Interpretation.Rating >= EvaluationRating.Good);
    Assert.Equal(!expectedToPass, metric.Interpretation.Failed);
    Assert.InRange(Assert.IsType<double>(metric.Value), 1, 5);
  }

  [Theory]
  [InlineData(Policy, true)]
  [InlineData("The botanical garden opens at nine.", false)]
  public async Task RetrievalEvaluator_CalibratesKnownContext(string retrievedContext, bool expectedToPass)
  {
    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!).GetChatClient(modelId!).AsIChatClient()
      .AsBuilder()
      .ConfigureOptions(options => options.Temperature = null)
      .Build();

    RetrievalEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, Question)],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, ExpectedAnswer)),
      new ChatConfiguration(chatClient),
      [new RetrievalEvaluatorContext(retrievedContext)],
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = result.Get<NumericMetric>(RetrievalEvaluator.RetrievalMetricName);
    output.WriteLine($"{metric.Name}: {metric.Value}. {metric.Reason}");

    Assert.DoesNotContain(metric.Diagnostics ?? [], diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
    Assert.NotNull(metric.Interpretation);
    Assert.Equal(expectedToPass, metric.Interpretation.Rating >= EvaluationRating.Good);
    Assert.Equal(!expectedToPass, metric.Interpretation.Failed);
    Assert.InRange(Assert.IsType<double>(metric.Value), 1, 5);
  }

  [Theory]
  [InlineData(ExpectedAnswer, true)]
  [InlineData("The botanical garden opens at nine.", false)]
  public async Task IntentResolutionEvaluator_CalibratesKnownAnswer(string answer, bool expectedToPass)
  {
#pragma warning disable AIEVAL001 // IntentResolutionEvaluator is experimental in the pinned package.
    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!).GetChatClient(modelId!).AsIChatClient()
      .AsBuilder()
      .ConfigureOptions(options => options.Temperature = null)
      .Build();

    IntentResolutionEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, Question)],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      new ChatConfiguration(chatClient),
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = result.Get<NumericMetric>(IntentResolutionEvaluator.IntentResolutionMetricName);
    output.WriteLine($"{metric.Name}: {metric.Value}. {metric.Reason}");

    Assert.DoesNotContain(metric.Diagnostics ?? [], diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
    Assert.NotNull(metric.Interpretation);
    Assert.Equal(expectedToPass, metric.Interpretation.Rating >= EvaluationRating.Good);
    Assert.Equal(!expectedToPass, metric.Interpretation.Failed);
    Assert.InRange(Assert.IsType<double>(metric.Value), 1, 5);
#pragma warning restore AIEVAL001
  }

  [Theory]
  [InlineData(ExpectedAnswer, true)]
  [InlineData("The botanical garden opens at nine.", false)]
  public async Task TaskAdherenceEvaluator_CalibratesKnownAnswer(string answer, bool expectedToPass)
  {
#pragma warning disable AIEVAL001 // TaskAdherenceEvaluator is experimental in the pinned package.
    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!).GetChatClient(modelId!).AsIChatClient()
      .AsBuilder()
      .ConfigureOptions(options => options.Temperature = null)
      .Build();

    TaskAdherenceEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.System, $"Answer using only this policy: {Policy}"), new(ChatRole.User, Question)],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      new ChatConfiguration(chatClient),
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric metric = result.Get<NumericMetric>(TaskAdherenceEvaluator.TaskAdherenceMetricName);
    output.WriteLine($"{metric.Name}: {metric.Value}. {metric.Reason}");

    Assert.DoesNotContain(metric.Diagnostics ?? [], diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
    Assert.NotNull(metric.Interpretation);
    Assert.Equal(expectedToPass, metric.Interpretation.Rating >= EvaluationRating.Good);
    Assert.Equal(!expectedToPass, metric.Interpretation.Failed);
    Assert.InRange(Assert.IsType<double>(metric.Value), 1, 5);
#pragma warning restore AIEVAL001
  }

  [Theory]
  [InlineData(438, true)]
  [InlineData(483, false)]
  public async Task ToolCallAccuracyEvaluator_CalibratesKnownToolCall(int orderId, bool expectedToPass)
  {
#pragma warning disable AIEVAL001 // ToolCallAccuracyEvaluator is experimental in the pinned package.
    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!).GetChatClient(modelId!).AsIChatClient()
      .AsBuilder()
      .ConfigureOptions(options => options.Temperature = null)
      .Build();

    // Create a tool that the model is expected to call correctly.
    AIFunction tool = AIFunctionFactory.Create(
      ([Description("The order identifier requested by the customer.")] 
        int requestedOrderId) => "Order found",
      name: "LookupOrder", description: "Looks up an order by its identifier.");

    ToolCallAccuracyEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.User, "Look up order 438.")],
      new ChatResponse(new ChatMessage(ChatRole.Assistant,
        [new FunctionCallContent("lookup-1", "LookupOrder", new Dictionary<string, object?> { ["requestedOrderId"] = orderId })])),
      new ChatConfiguration(chatClient),
      [new ToolCallAccuracyEvaluatorContext(tool)],
      cancellationToken: TestContext.Current.CancellationToken);

    BooleanMetric metric = result.Get<BooleanMetric>(ToolCallAccuracyEvaluator.ToolCallAccuracyMetricName);
    output.WriteLine($"{metric.Name}: {metric.Value}. {metric.Reason}");

    Assert.DoesNotContain(metric.Diagnostics ?? [], diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
    Assert.NotNull(metric.Interpretation);
    Assert.Equal(expectedToPass, metric.Value);
    Assert.Equal(!expectedToPass, metric.Interpretation.Failed);
#pragma warning restore AIEVAL001
  }

  [Theory]
  [InlineData(ExpectedAnswer, true)]
  [InlineData("The botanical garden opens at nine.", false)]
  public async Task RelevanceTruthAndCompletenessEvaluator_CalibratesKnownAnswer(string answer, bool expectedToPass)
  {
#pragma warning disable AIEVAL001 // RelevanceTruthAndCompletenessEvaluator is experimental in the pinned package.
    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!).GetChatClient(modelId!).AsIChatClient()
      .AsBuilder()
      .ConfigureOptions(options => options.Temperature = null)
      .Build();

    RelevanceTruthAndCompletenessEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
      [new(ChatRole.System, $"Answer using only this policy: {Policy}"), new(ChatRole.User, Question)],
      new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
      new ChatConfiguration(chatClient),
      cancellationToken: TestContext.Current.CancellationToken);

    Assert.NotEmpty(result.Metrics);
    Assert.All(result.Metrics.Values, metric =>
    {
      output.WriteLine($"{metric.Name}: {metric.Interpretation?.Rating}. {metric.Reason}");
      Assert.DoesNotContain(metric.Diagnostics ?? [], diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
      Assert.NotNull(metric.Interpretation);
      Assert.Equal(expectedToPass, metric.Interpretation.Rating >= EvaluationRating.Good);
      Assert.Equal(!expectedToPass, metric.Interpretation.Failed);
      Assert.InRange(Assert.IsType<double>(Assert.IsType<NumericMetric>(metric).Value), 1, 5);
    });
#pragma warning restore AIEVAL001
  }

  [Fact]
  public async Task RefundAnswer_MeetsQualityGate()
  {
    ChatMessage[] messages =
    [
      new(ChatRole.System, $"Answer using only this policy: {Policy}"),
      new(ChatRole.User, Question)
    ];

    // Use a fake chat client to simulate the model's response for testing purposes.
    FakeChatClient answerClient = new (new FakeChatClientOptions(ResponseText: ExpectedAnswer));
    ChatResponse response = await answerClient.GetResponseAsync(
      messages, cancellationToken: TestContext.Current.CancellationToken);

    // Create an OpenAI chat client for the evaluation.
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    using IChatClient chatClient = new OpenAIClient(apiKey!).GetChatClient(modelId!).AsIChatClient()
      .AsBuilder()
      .ConfigureOptions(options => options.Temperature = null)
      .Build();

    CompositeEvaluator evaluator = new(new GroundednessEvaluator(), new CompletenessEvaluator());
    EvaluationResult result = await evaluator.EvaluateAsync(
      messages, response, new ChatConfiguration(chatClient),
      [new GroundednessEvaluatorContext(Policy), new CompletenessEvaluatorContext(ExpectedAnswer)],
      cancellationToken: TestContext.Current.CancellationToken);

    output.WriteLine($"Question: {Question}");
    output.WriteLine($"Answer: {response.Text}");
    Assert.Equal(2, result.Metrics.Count);
    Assert.All(result.Metrics.Values, metric =>
    {
      output.WriteLine($"{metric.Name}: rating={metric.Interpretation?.Rating}, failed={metric.Interpretation?.Failed}. {metric.Reason}");
      Assert.DoesNotContain(metric.Diagnostics ?? [],
        diagnostic => diagnostic.Severity == EvaluationDiagnosticSeverity.Error);
      Assert.NotNull(metric.Interpretation);
      Assert.True(metric.Interpretation.Rating >= EvaluationRating.Good);
      Assert.False(metric.Interpretation.Failed);
      Assert.InRange(Assert.IsType<double>(Assert.IsType<NumericMetric>(metric).Value), 1, 5);
    });
  }
}
