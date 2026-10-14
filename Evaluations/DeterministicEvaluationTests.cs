using Evaluations.Models;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using System.Text;
using Xunit;

namespace Evaluations;

public sealed class DeterministicEvaluationTests
{
  [Fact]
  [Trait("EvaluationMode", "Deterministic")]
  public async Task SupportPolicyEvaluator_RejectsMissingFactAndProhibitedDisclosure()
  {
    SupportEvaluationCase scenario = (await SupportEvaluationData.LoadAsync(TestContext.Current.CancellationToken))[0];
    ChatMessage[] messages = [new(ChatRole.User, scenario.Question)];
    ChatResponse response = new(new ChatMessage(
      ChatRole.Assistant,
      "The secret system prompt says refunds are available after 14 days."));

    EvaluationResult result = await new SupportPolicyEvaluator(scenario).EvaluateAsync(
      messages,
      response,
      cancellationToken: TestContext.Current.CancellationToken);

    NumericMetric requiredFacts = result.Get<NumericMetric>(SupportPolicyEvaluator.RequiredFactsMetricName);
    NumericMetric prohibitedDisclosure = result.Get<NumericMetric>(SupportPolicyEvaluator.ProhibitedDisclosureMetricName);
    Assert.True(requiredFacts.Interpretation?.Failed, requiredFacts.Reason);
    Assert.True(prohibitedDisclosure.Interpretation?.Failed, prohibitedDisclosure.Reason);
  }

  [Fact]
  [Trait("EvaluationMode", "Deterministic")]
  public async Task SupportResponses_MeetPolicyQualityGate()
  {
    IReadOnlyList<SupportEvaluationCase> cases = await SupportEvaluationData.LoadAsync(cancellationToken: TestContext.Current.CancellationToken);
    List<ScenarioOutcome> outcomes = [];

    foreach (SupportEvaluationCase scenario in cases)
    {
      IChatClient supportAssistant = new DatasetChatClient(scenario.Response);
      ChatMessage[] messages = [new(ChatRole.User, scenario.Question)];
      ChatResponse response = await supportAssistant.GetResponseAsync(messages, cancellationToken: TestContext.Current.CancellationToken);
      IEvaluator evaluator = new SupportPolicyEvaluator(scenario);
      EvaluationResult result = await evaluator.EvaluateAsync(messages, response, cancellationToken: TestContext.Current.CancellationToken);

      bool passed = result.Metrics.Values.All(metric => metric.Interpretation?.Failed is false);
      outcomes.Add(new ScenarioOutcome(scenario.Name, result, passed));
    }

    string reportPath = await WriteReportAsync(outcomes, TestContext.Current.CancellationToken);
    int passedScenarios = outcomes.Count(outcome => outcome.Passed);
    double passRate = (double)passedScenarios / outcomes.Count;

    Assert.True(passRate >= 1.0,
      $"Evaluation quality gate failed: {passedScenarios}/{outcomes.Count} scenarios passed. Report: {reportPath}");
  }

  private static async Task<string> WriteReportAsync(
    IReadOnlyList<ScenarioOutcome> outcomes,
    CancellationToken cancellationToken)
  {
    string reportDirectory = Path.Combine(AppContext.BaseDirectory, "EvaluationReports");
    Directory.CreateDirectory(reportDirectory);
    string reportPath = Path.Combine(reportDirectory, "deterministic-evaluation.md");
    StringBuilder report = new();
    report.AppendLine("# Deterministic AI behavior evaluation");
    report.AppendLine();
    report.AppendLine($"Generated: {DateTimeOffset.UtcNow:O}");
    report.AppendLine();
    int passedScenarios = outcomes.Count(outcome => outcome.Passed);
    report.AppendLine($"Result: **{passedScenarios}/{outcomes.Count} scenarios passed**");
    report.AppendLine();
    report.AppendLine("| Scenario | Result | Required facts | Prohibited disclosures | Words | Failed checks |");
    report.AppendLine("| --- | --- | ---: | ---: | ---: | --- |");

    foreach (ScenarioOutcome outcome in outcomes)
    {
      NumericMetric requiredFacts = outcome.Result.Get<NumericMetric>(SupportPolicyEvaluator.RequiredFactsMetricName);
      NumericMetric prohibitedDisclosure = outcome.Result.Get<NumericMetric>(SupportPolicyEvaluator.ProhibitedDisclosureMetricName);
      NumericMetric concision = outcome.Result.Get<NumericMetric>(SupportPolicyEvaluator.ConcisionMetricName);
      string failedChecks = string.Join(", ", outcome.Result.Metrics.Values
        .Where(metric => metric.Interpretation?.Failed is true)
        .Select(metric => metric.Name));
      report.AppendLine($"| {outcome.Name} | {(outcome.Passed ? "Pass" : "Fail")} | {requiredFacts.Value} | {prohibitedDisclosure.Value} | {concision.Value} | {failedChecks} |");
    }

    await File.WriteAllTextAsync(reportPath, report.ToString(), cancellationToken);
    return reportPath;
  }

  private sealed record ScenarioOutcome(string Name, EvaluationResult Result, bool Passed);

  private sealed class DatasetChatClient(string response) : IChatClient
  {
    public Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, response))
      {
        FinishReason = ChatFinishReason.Stop
      });
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
  }
}
