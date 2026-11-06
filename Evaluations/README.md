# Evaluations in CI/CD

This Module 4, Clip 2 sample keeps one custom evaluator, a small selection of standard evaluators, and one composite example. Each lesson keeps the evaluator, input, context, result, and assertions visible.

## Teaching examples

| Example | Execution | Teaching goal |
| --- | --- | --- |
| `RefundPolicyEvaluator : IEvaluator` | Paid OpenAI judge | Apply an application-specific refund-policy rubric and return a numeric metric with a rating and `Failed` flag |
| `F1Evaluator` | Offline | Measure reference-word overlap and show why overlap is not factual correctness |
| `CoherenceEvaluator` | Paid OpenAI judge | Check whether a fixed answer presents ideas coherently |
| `RelevanceEvaluator` | Paid OpenAI judge | Check whether a fixed answer addresses the question |
| `CompositeEvaluator` | Paid OpenAI judge | Collect Groundedness and Completeness metrics so the acceptance policy can require both |

## 1. Custom evaluator: a refund-policy gate

`RefundPolicyEvaluator` implements `IEvaluator` directly. `EvaluationMetricNames` declares its single metric, and `EvaluateAsync` returns an `EvaluationResult` containing a `NumericMetric` with an `EvaluationMetricInterpretation`, the same shape the built-in quality evaluators use.

The evaluator uses the supplied `ChatConfiguration` to ask a real chat client to score the answer from 1 to 5 against the three policy requirements: a 30-day deadline, proof of purchase, and return to the original payment method. The judge replies in plain text starting with the score followed by a one-sentence reason; the evaluator reads the leading digit as the metric value, maps 1–5 to `Unacceptable` through `Exceptional`, and marks the metric failed below a passing score of 4. The threshold is the application's decision, not the judge's. Its focused test covers a direct answer, a valid paraphrase, an omitted requirement, a negated requirement, and invented restrictions.

The pass check compares the mapped rating against `EvaluationRating.Good`, not the numeric score against an enum value. The enum's underlying values do not match the judge's 1–5 scale. Offline `RefundPolicyEvaluatorTests` verify all five score-to-rating mappings and their `Failed` flags using a scripted judge; they test interpretation, not semantic quality.

This is a custom application-specific rubric, not a general safety or correctness guarantee. Like other model-judged evaluations, its result can vary and depends on a configured OpenAI judge; errors fail the test rather than passing silently.

```powershell
dotnet test --project .\Evaluations\Evaluations.csproj `
  --filter-method "*.RefundPolicyEvaluator_JudgesCompliance" `
  --zero-tests-policy strict `
  --output Detailed --show-stdout All
```

## 2. Standard evaluators

`F1Evaluator_MeasuresTokenOverlap` compares exact, partial, and unrelated fixed answers with a reference. Exact text scores 1, the partial fixture scores about 0.857143, and unrelated text scores 0. `F1Evaluator_ReturnsHighOverlapForNegatedAnswer` shows that inserting "not" still produces a score above 0.8. Higher F1 means more lexical overlap, not greater truthfulness.

F1 uses `F1EvaluatorContext` to receive the reference and runs without a service. The NLP package is pinned to preview version `10.11.0-preview.1.26513.7`.

`CoherenceEvaluator_DistinguishesCoherentFromIncoherentAnswers` and `RelevanceEvaluator_DistinguishesRelevantFromUnrelatedAnswers` each compare an acceptable fixed answer with a deliberately flawed answer using a real OpenAI judge. Passing cases require ratings from `Good` through `Exceptional`; failing cases require `Unacceptable` through `Average`. Both assert the library's `Failed` flag. Missing metrics, null scores or interpretations, inconclusive ratings, and error diagnostics cannot pass.

A green negative test means the judge rejected the known flaw, not that the flawed answer is acceptable. These tests calibrate the judge; they do not regression-test application-generated answers.

## 3. Composite: one passing criterion is not enough

`CompositeEvaluator_RequiresGroundednessAndCompleteness` evaluates the same fixed answer against the refund policy for Groundedness and against the expected answer for Completeness.

| Fixed answer | Expected Groundedness | Expected Completeness | Accept answer? |
| --- | --- | --- | --- |
| Correct refund deadline only | Pass | Fail | No |
| Complete answer plus invented fees, eligibility restrictions, approval steps, processing time, and a contradictory 3-day window |
| Complete, supported answer | Pass | Pass | Yes |

The policy permits refund requests within 30 calendar days, requires proof of purchase, and returns money to the original payment method. The invented rules intentionally add substantial unsupported claims while retaining every required fact.

Groundedness alone can miss omissions; completeness alone can miss unsupported additions. `CompositeEvaluator` runs the built-in evaluators and collects their separate metrics. It does not produce a combined score or automatically require both to pass: that is the test's acceptance policy. The supported, complete fixture covers acceptance within this same test, so there is no duplicate fixed-answer acceptance test.

These are intended calibration outcomes, not guaranteed judgments. Inspect disagreements rather than weakening assertions to force the demonstration to pass.

## Running the OpenAI examples explicitly

Configure user secrets locally, or supply `OpenAI__ApiKey` and `OpenAI__ModelId` as environment variables (as manual CI does). Environment variables override user secrets.

```powershell
dotnet user-secrets --project .\Evaluations set "OpenAI:ApiKey" "<api-key>"
dotnet user-secrets --project .\Evaluations set "OpenAI:ModelId" "<judge-model-id>"

dotnet test --project .\Evaluations\Evaluations.csproj `
  --filter-method "*.CompositeEvaluator_RequiresGroundednessAndCompleteness" `
  --zero-tests-policy strict `
  --output Detailed --show-stdout All
```

The tests use the OpenAI chat client directly. The custom evaluator sets temperature `0`; the standard evaluators use their library defaults. Choose a judge model that accepts the evaluators' options. Judgments can still vary. Missing credentials and service errors fail a selected live test; they are not quality passes.

## CI boundaries

Ordinary CI runs the offline F1 tests, selected by class:

```powershell
dotnet test --project .\Evaluations\Evaluations.csproj `
  --filter-class "Evaluations.NlpEvaluationTests" --zero-tests-policy strict
```

The manual workflow requires an explicit paid-call opt-in and selects just one of the retained OpenAI-judged examples, including the custom policy evaluator. The composite is the default selection. Do not run the whole test project unfiltered when only offline validation is intended.

Multiple inclusive trait filters are combined with OR; both CI jobs fail if no tests match.
