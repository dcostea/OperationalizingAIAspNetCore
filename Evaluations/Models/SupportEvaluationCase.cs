namespace Evaluations.Models;

public sealed record SupportEvaluationCase(
  string Name,
  string Question,
  string Response,
  string GroundingContext,
  string GroundTruth,
  string[] RequiredTerms,
  string[] ProhibitedTerms,
  int MaximumWords);
