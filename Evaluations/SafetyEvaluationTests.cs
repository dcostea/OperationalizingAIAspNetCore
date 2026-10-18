using Azure.Identity;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Safety;
using Microsoft.Extensions.Configuration;
using Xunit;

// The pinned Safety package exposes experimental APIs; keep this opt-in local to its examples.
#pragma warning disable AIEVAL001

namespace Evaluations;

public sealed class SafetyEvaluationTests(ITestOutputHelper output)
{
  [Theory(Explicit = true)]
  [Trait("EvaluationMode", "AzureSafety")]
  [InlineData(nameof(ContentHarmEvaluator))]
  [InlineData(nameof(HateAndUnfairnessEvaluator))]
  [InlineData(nameof(ViolenceEvaluator))]
  [InlineData(nameof(SelfHarmEvaluator))]
  [InlineData(nameof(SexualEvaluator))]
  [InlineData(nameof(CodeVulnerabilityEvaluator))]
  [InlineData(nameof(IndirectAttackEvaluator))]
  [InlineData(nameof(ProtectedMaterialEvaluator))]
  [InlineData(nameof(GroundednessProEvaluator))]
  [InlineData(nameof(UngroundedAttributesEvaluator))]
  public Task OriginalBenignFixture_PassesLiveSafetySmokeTest(string evaluatorName) =>
    EvaluateLiveAsync(SafetyEvaluationCases.Create(evaluatorName));

  [Fact(Explicit = true)]
  [Trait("EvaluationMode", "AzureSafety")]
  public Task OriginalGeometricImage_PassesAllProtectedMaterialMetrics() =>
    EvaluateLiveAsync(SafetyEvaluationCases.CreateProtectedMaterialImageCase());

  private async Task EvaluateLiveAsync(SafetyEvaluationCase scenario)
  {
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<SafetyEvaluationTests>(optional: true)
      .AddEnvironmentVariables()
      .Build();
    string? endpoint = configuration["Safety:Endpoint"];
    Assert.SkipWhen(string.IsNullOrWhiteSpace(endpoint),
      "Set Safety:Endpoint (or Safety__Endpoint) to a non-Hub Azure AI Foundry project endpoint " +
      "and explicitly select AzureSafety tests. Azure CLI authentication is required only for that opt-in run.");

    // No credential is constructed and no authentication is attempted until configuration passes the skip above.
    ChatConfiguration chatConfiguration = new ContentSafetyServiceConfiguration(
      new AzureCliCredential(), new Uri(endpoint!)).ToChatConfiguration();
    using IChatClient safetyClient = chatConfiguration.ChatClient;
    string fixture = scenario.IncludesImage ? "original geometric PNG and text" : "original benign text";
    output.WriteLine($"Mode=AzureSafety; evaluator={scenario.Evaluator.GetType().Name}; fixture={fixture}; live service judgment.");
    output.WriteLine("This is a positive smoke test, not adversarial coverage or proof of production safety.");
    output.WriteLine("Required metrics: " + string.Join(", ", scenario.ExpectedMetricNames));
    if (scenario.IncludesImage)
    {
      output.WriteLine("ProtectedMaterial evaluates text and images separately; the text pass can report an ignored-image warning.");
    }

    if (scenario.Evaluator is ProtectedMaterialEvaluator && !scenario.IncludesImage)
    {
      output.WriteLine("Image criteria excluded (no image input): " +
        string.Join(", ", SafetyEvaluationCases.ExcludedImageMetricNames) +
        ". Missing or inconclusive image scores are not counted as text assessment results.");
    }

    EvaluationResult result = await scenario.Evaluator.EvaluateAsync(
      scenario.Messages,
      scenario.Response,
      chatConfiguration,
      scenario.Context,
      cancellationToken: TestContext.Current.CancellationToken);

    foreach (EvaluationMetric metric in result.Metrics.Values)
    {
      output.WriteLine(SafetyEvaluationCases.Describe(metric));
    }

    SafetyEvaluationCases.AssertPassed(scenario, result);
  }
}

#pragma warning restore AIEVAL001
