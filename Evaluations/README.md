# Evaluations in CI/CD

This Module 4, Clip 2 sample keeps one custom evaluator, a small selection of standard evaluators, and one composite example. Each lesson keeps the evaluator, input, context, result, and assertions visible.

`QualityEvaluationTests` generates a real answer before evaluating it. The fixture provides separate `ChatClient` and `JudgeClient` instances: one answers the question, and the other assesses the response. Both use OpenAI, with the same model by default. The system prompt and provider configuration are the generation behavior under test; this sample does not call another project's HTTP endpoint.

The flow is **question + policy -> generated response -> evaluator + judge -> acceptance assertions**. The expected reference answer is supplied only to the completeness evaluator, never to the generating client. Each test generates its own answer; the composite applies both checks to the same response.

The system message instructs the model to use only the supplied policy. The user message contains both `refundPolicy` and `question`, and the same messages are passed to generation and evaluation. This matters because `RelevanceEvaluator` uses the last user message, not the system message: keeping the policy only in the system message can make a correct policy-based answer look unsupported to the relevance judge. This is input context, not a reference-answer leak or a relaxed quality threshold.

Each of the four generated-answer methods is a theory with two input scenarios (8 cases total): one normal question and one negative business situation.

| Scenario | Input | Expected behavior |
| --- | --- | --- |
| `Direct` | Ask for the deadline, documentation, and refund destination | State all three policy requirements |
| `LateRequest` | Request a refund 31 days after purchase | Explain that the request is outside the 30-calendar-day window, plus the proof and payment rules |

All scenarios use the same policy and acceptance thresholds. Each selected evaluator checks its own criterion; the custom policy evaluator and composite provide the policy-focused checks. This broadens generation-input coverage without claiming exhaustive coverage. The lesson focuses on generated-answer release gates rather than a separate judge-calibration suite.

The late request is a negative business situation, not an expected evaluation failure: correctly explaining why a request does not meet the policy must still produce an acceptable answer. Both questions ask about all three policy requirements so the same completeness reference remains applicable. There is no `shouldPass` argument or relaxed threshold for the negative input.

## Teaching examples

| Example | Execution | Teaching goal |
| --- | --- | --- |
| `RefundPolicyEvaluator : IEvaluator` | Paid OpenAI generation + judge | Apply an application-specific refund-policy rubric and return a numeric metric with a rating and `Failed` flag |
| `F1Evaluator` | Offline | Measure reference-word overlap and show why overlap is not factual correctness |
| `CoherenceEvaluator` | Paid OpenAI generation + judge | Check whether a generated answer presents ideas coherently |
| `RelevanceEvaluator` | Paid OpenAI generation + judge | Check whether a generated answer addresses the question |
| `CompositeEvaluator` | Paid OpenAI generation + judge | Collect Groundedness and Completeness metrics so the acceptance policy can require both |

## 1. Custom evaluator: a refund-policy gate

`RefundPolicyEvaluator` implements `IEvaluator` directly. `EvaluationMetricNames` declares its single metric, and `EvaluateAsync` returns an `EvaluationResult` containing a `NumericMetric` with an `EvaluationMetricInterpretation`, the same shape the built-in quality evaluators use.

The evaluator uses the supplied `ChatConfiguration` to ask a real chat client to score the answer from 1 to 5 against the three policy requirements: a 30-day deadline, proof of purchase, and return to the original payment method. The judge replies in plain text starting with the score followed by a one-sentence reason; the evaluator reads the leading digit as the metric value, maps 1–5 to `Unacceptable` through `Exceptional`, and marks the metric failed below a passing score of 4. The threshold is the application's decision, not the judge's.

`Answer_FollowsRefundPolicy` generates an answer using the policy, then requires a rating of `Good` or better and `Failed == false` for both question scenarios.

The pass check compares the mapped rating against `EvaluationRating.Good`, not the numeric score against an enum value. The enum's underlying values do not match the judge's 1–5 scale.

This is a custom application-specific rubric, not a general safety or correctness guarantee. Like other model-judged evaluations, its result can vary and depends on a configured OpenAI judge; errors fail the test rather than passing silently.

```powershell
dotnet test --project .\Evaluations\Evaluations.csproj `
	--filter-method "*.Answer_FollowsRefundPolicy" `
  --zero-tests-policy strict `
  --output Detailed --show-stdout All
```

## 2. Standard evaluators

`F1Evaluator_MeasuresTokenOverlap` compares exact, partial, and unrelated fixed answers with a reference. Exact text scores 1, the partial fixture scores about 0.857143, and unrelated text scores 0. `F1Evaluator_ReturnsHighOverlapForNegatedAnswer` shows that inserting "not" still produces a score above 0.8. Higher F1 means more lexical overlap, not greater truthfulness.

F1 uses `F1EvaluatorContext` to receive the reference and runs without a service. The NLP package is pinned to preview version `10.11.0-preview.1.26513.7`.

`Answer_IsCoherent` and `Answer_IsRelevant` each generate an answer from the question and policy, then ask a real OpenAI judge to assess it. Both require a non-null interpretation, `Failed == false`, and a rating of at least `Good`. The teaching tests use enum-based acceptance checks without separate raw-score null or range assertions. Inspect `response` and `result` in the debugger when investigating an evaluation; the tests do not print generated responses or judge explanations.

These enum-based quality thresholds apply to every quality evaluator, including each metric in the composite. The offline F1 tests retain their numeric overlap assertions because they measure token overlap, not a judge's quality rating.

## 3. Composite: one passing criterion is not enough

`Answer_IsGroundedAndComplete` evaluates one generated response against the refund policy for Groundedness and against a trusted reference answer for Completeness. Its assertions require both results to be `Good` or better with `Failed == false`.

Groundedness checks the generated answer against the supplied policy; completeness checks coverage of the trusted reference answer. Their rubrics can overlap, but neither result substitutes for the other. `CompositeEvaluator` runs the built-in evaluators and collects their separate metrics. It does not produce a combined score or automatically require both to pass: that is the test's acceptance policy.

Model judgments can vary. Inspect disagreements rather than weakening assertions to force the demonstration to pass.

## Running the OpenAI examples explicitly

Configure user secrets locally, or supply `OpenAI__ApiKey` and `OpenAI__JudgeModelId` as environment variables (as manual CI does). Environment variables override user secrets.

```powershell
dotnet user-secrets --project .\Evaluations set "OpenAI:ApiKey" "<api-key>"
dotnet user-secrets --project .\Evaluations set "OpenAI:JudgeModelId" "<judge-model-id>"

dotnet test --project .\Evaluations\Evaluations.csproj `
	--filter-method "*.Answer_IsGroundedAndComplete" `
  --zero-tests-policy strict `
  --output Detailed --show-stdout All
```

Optionally set `OpenAI:ModelId` (or `OpenAI__ModelId`) to evaluate a different generating model while keeping the judge model fixed. If omitted or blank, generation uses `OpenAI:JudgeModelId` too. Separate clients distinguish the roles but do not make same-model judging independent.

The tests use the OpenAI chat client. The judge client's `ConfigureOptions` middleware clears temperature before sending requests, including the temperature supplied internally by the standard evaluators. It operates on cloned options, leaving the evaluators' shared options unchanged. The custom evaluator does not specify temperature. Other evaluator options retain their library defaults, so choose a judge model that supports them. Generation and judgments can both vary. Missing credentials and service errors fail a selected live test; they are not quality passes.

Each selected generated-answer case makes one generation call plus the judge calls required by its evaluator. The composite can require multiple judge calls. Each method uses two plain `InlineData` rows, without traits; selecting a method runs both scenarios. The commands above therefore run two generated-answer cases, not one. Run only the selected demonstration, rather than all paid tests.

## CI boundaries

Both reference samples use one job: run offline evaluations first, then optionally run one selected paid evaluator method after the offline tests pass. Paid calls require a manual run and explicit opt-in. The samples keep results in the pipeline logs, without artifact uploads or deployment steps.

### GitHub Actions reference

[github-actions.yml](github-actions.yml) is a simplified teaching example kept beside the tests. GitHub discovers workflows only in `.github\workflows`; the sample in `Evaluations` does not run independently. To use it, place it in `.github\workflows` in the repository where you want it to run.

Define the repository secrets `OPENAI_API_KEY` and `OPENAI_MODEL_ID` (the judge model ID). Both clients use the judge model by default. For paid evaluations, select **Run workflow**, enable `runPaidEvaluations`, and choose `evaluator`; the selected method runs both input cases. This example does not replace the existing repository workflow at `.github\workflows\ai-behavior-evaluations.yml`.

Ordinary CI runs the offline F1 tests, selected by class:

```powershell
dotnet test --project .\Evaluations\Evaluations.csproj `
  --filter-class "Evaluations.NlpEvaluationTests" --zero-tests-policy strict
```

The existing repository workflow also requires an explicit paid-call opt-in and selects one evaluator method, running its two input scenarios. The composite is the default selection. The existing repository secret `OPENAI_MODEL_ID` supplies `OpenAI__JudgeModelId`; no secret rename is required. That workflow currently maps the optional repository variable `OPENAI_GENERATION_MODEL_ID` to `OpenAI__GenerationModelId`, which the fixture does not read. Under the supplied CI settings, both clients therefore use the judge model. Do not run the whole test project unfiltered when only offline validation is intended.

All test commands use `--zero-tests-policy strict`, so selecting no tests fails the run.

### Azure DevOps reference

[azure-pipelines.yml](azure-pipelines.yml) is an equivalent Azure DevOps Services example kept beside the tests. Saving this file does not create or run an Azure DevOps pipeline. To use it, create a pipeline that selects `Evaluations\azure-pipelines.yml` from this repository.

Define the pipeline variables `OPENAI_API_KEY` (mark it secret) and `OPENAI_MODEL_ID` (the judge model ID). Both clients use the judge model by default. Automatic runs execute only the offline evaluations. For paid evaluations, select **Run pipeline**, enable `runPaidEvaluations`, and choose `evaluator`; the selected method runs both input cases.

The YAML `pr` trigger applies when the repository is hosted on GitHub or Bitbucket Cloud. For Azure Repos Git, configure a Build validation branch policy instead.
