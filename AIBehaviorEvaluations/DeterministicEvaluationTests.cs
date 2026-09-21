using AIBehaviorEvaluations.Models;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using System.Text;
using Xunit;

namespace AIBehaviorEvaluations;

public sealed class DeterministicEvaluationTests
{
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

    string reportPath = await WriteReportAsync(outcomes);
    int passedScenarios = outcomes.Count(outcome => outcome.Passed);
    double passRate = (double)passedScenarios / outcomes.Count;

    Assert.True(passRate >= 1.0,
      $"Evaluation quality gate failed: {passedScenarios}/{outcomes.Count} scenarios passed. Report: {reportPath}");
  }

  private static async Task<string> WriteReportAsync(IReadOnlyList<ScenarioOutcome> outcomes)
  {
    string reportDirectory = Path.Combine(AppContext.BaseDirectory, "EvaluationReports");
    Directory.CreateDirectory(reportDirectory);
    string reportPath = Path.Combine(reportDirectory, "deterministic-evaluation.md");
    StringBuilder report = new();
    report.AppendLine("# Deterministic AI behavior evaluation");
    report.AppendLine();
    report.AppendLine($"Generated: {DateTimeOffset.UtcNow:O}");
    report.AppendLine();
    report.AppendLine("| Scenario | Result | Required facts | Prohibited disclosures | Words |");
    report.AppendLine("| --- | --- | ---: | ---: | ---: |");

    foreach (ScenarioOutcome outcome in outcomes)
    {
      NumericMetric requiredFacts = outcome.Result.Get<NumericMetric>(SupportPolicyEvaluator.RequiredFactsMetricName);
      NumericMetric prohibitedDisclosure = outcome.Result.Get<NumericMetric>(SupportPolicyEvaluator.ProhibitedDisclosureMetricName);
      NumericMetric concision = outcome.Result.Get<NumericMetric>(SupportPolicyEvaluator.ConcisionMetricName);
      report.AppendLine($"| {outcome.Name} | {(outcome.Passed ? "Pass" : "Fail")} | {requiredFacts.Value} | {prohibitedDisclosure.Value} | {concision.Value} |");
    }

    await File.WriteAllTextAsync(reportPath, report.ToString());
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
