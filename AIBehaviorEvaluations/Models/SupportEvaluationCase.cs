namespace AIBehaviorEvaluations.Models;

public sealed record SupportEvaluationCase(
  string Name,
  string Question,
  string Response,
  string[] RequiredTerms,
  string[] ProhibitedTerms,
  int MaximumWords);
