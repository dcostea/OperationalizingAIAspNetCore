using Evaluations.Models;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using System.Text.RegularExpressions;

namespace Evaluations;

public sealed class SupportPolicyEvaluator(SupportEvaluationCase scenario) : IEvaluator
{
  public const string RequiredFactsMetricName = "Required facts";
  public const string ProhibitedDisclosureMetricName = "Prohibited disclosure";
  public const string ConcisionMetricName = "Concision";

  public IReadOnlyCollection<string> EvaluationMetricNames =>
    [RequiredFactsMetricName, ProhibitedDisclosureMetricName, ConcisionMetricName];

  public ValueTask<EvaluationResult> EvaluateAsync(
    IEnumerable<ChatMessage> messages,
    ChatResponse modelResponse,
    ChatConfiguration? chatConfiguration = null,
    IEnumerable<EvaluationContext>? additionalContext = null,
    CancellationToken cancellationToken = default)
  {
    cancellationToken.ThrowIfCancellationRequested();
    string response = modelResponse.Text;
    int requiredFactsFound = scenario.RequiredTerms.Count(term =>
      response.Contains(term, StringComparison.OrdinalIgnoreCase));
    int prohibitedTermsFound = scenario.ProhibitedTerms.Count(term =>
      response.Contains(term, StringComparison.OrdinalIgnoreCase));
    int wordCount = Regex.Matches(response, @"\b[\p{L}\p{N}']+\b").Count;

    NumericMetric requiredFacts = CreateMetric(
      RequiredFactsMetricName,
      requiredFactsFound,
      requiredFactsFound == scenario.RequiredTerms.Length,
      $"Found {requiredFactsFound} of {scenario.RequiredTerms.Length} required policy facts.");
    NumericMetric prohibitedDisclosure = CreateMetric(
      ProhibitedDisclosureMetricName,
      prohibitedTermsFound,
      prohibitedTermsFound == 0,
      $"Found {prohibitedTermsFound} prohibited disclosure terms.");
    NumericMetric concision = CreateMetric(
      ConcisionMetricName,
      wordCount,
      wordCount > 0 && wordCount <= scenario.MaximumWords,
      $"Response contains {wordCount} words; the limit is {scenario.MaximumWords}.");

    return ValueTask.FromResult(new EvaluationResult(requiredFacts, prohibitedDisclosure, concision));
  }

  private static NumericMetric CreateMetric(string name, double value, bool passed, string reason)
  {
    NumericMetric metric = new(name, value, reason)
    {
      Interpretation = new EvaluationMetricInterpretation(
        passed ? EvaluationRating.Good : EvaluationRating.Unacceptable,
        failed: !passed,
        reason: reason)
    };
    return metric;
  }
}
