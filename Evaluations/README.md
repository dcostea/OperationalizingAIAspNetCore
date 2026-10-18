# AI behavior evaluations

This Module 4, Clip 2 test project demonstrates that an AI endpoint can be available and still return behavior that should block a release.

It separates three execution modes:

- **Deterministic**: the custom policy gate, real offline NLP metrics, and scripted evaluator-contract tests run on every pull request without credentials or provider cost.
- **RealOpenAI**: the generated-answer composite and per-criterion Quality calibration tests are explicit, paid, probabilistic tests.
- **AzureSafety**: explicit smoke evaluations against the Azure AI Foundry evaluation service, using original benign text and an original geometric image.

All provider/service tests use `[Fact(Explicit = true)]` or `[Theory(Explicit = true)]`. Ordinary runs skip them even when credentials exist. Offline contract tests verify evaluator wiring and interpretation; they do **not** simulate or prove a model's semantic judgment.

The catalog covers **24 concrete built-in evaluator classes: 11 Quality, 3 NLP, and 10 Safety**, plus the existing custom `SupportPolicyEvaluator`. Factory-versus-assembly checks flag newly added concrete evaluators after package upgrades. It covers the shipped criteria, not every possible input modality, attack, language, or production scenario.

Both test projects use xUnit v3 on Microsoft.Testing.Platform. The repository's `global.json` selects the native .NET 10 `dotnet test` experience. Run the commands below from the repository root; use `--project` and `--filter-trait`, not VSTest's positional project path or `--filter` syntax.

## Deterministic quality gate

`Data\support-evaluation-cases.json` versions the scenarios, fixed answers, grounding context, ground truth, and expected checks. A fake dataset-backed `IChatClient` returns those answers without contacting a provider. `SupportPolicyEvaluator` implements the framework `IEvaluator` contract and checks:

- required terms;
- prohibited terms;
- word count.

These are deterministic text checks, not proof of factual correctness or complete disclosure protection. This mode demonstrates **scoring → report → release threshold**. It does not call an API endpoint or regenerate answers through the application's instructions and middleware, so it cannot by itself detect regressions in those components or in a changed model.

The quality-gate test requires every scenario to pass and writes `EvaluationReports/deterministic-evaluation.md` under the test output directory. A separate calibration test supplies a known-bad answer and proves that missing facts and prohibited disclosures are rejected.

```powershell
dotnet test --project .\Evaluations\Evaluations.csproj --filter-trait "EvaluationMode=Deterministic"
```

The CI workflow uploads that Markdown report as an artifact, including when the gate fails. The single `[Fact]` evaluates the whole dataset and applies an aggregate threshold. A `[Theory]` per case is an alternative presentation, not necessary for this lesson.

### Record the gate with the fake client

1. Run the deterministic command and open the report. All three fixed responses pass.
2. Temporarily change the `refund-policy` response from `30 days` to `14 days`, leaving its required terms unchanged.
3. Rerun: that scenario fails, the report identifies the failed check, and the test exits unsuccessfully. Explain that the same failure blocks the CI job.
4. Restore the fixed response and rerun to return the gate to green.

This deliberately changes a fixture to demonstrate the gate; it is not evidence that a live model regressed.

## Opt-in OpenAI evaluation

The original `RealOpenAIEvaluationTests.SupportAnswer_IsRelevantGroundedAndComplete` test asks OpenAI for a support response and uses one `CompositeEvaluator` to run three complementary model-graded checks concurrently:

- `RelevanceEvaluator` checks whether the answer addresses the customer question.
- `GroundednessEvaluator` receives `GroundednessEvaluatorContext` and checks the answer against the reference policy.
- `CompletenessEvaluator` receives `CompletenessEvaluatorContext` and checks whether the expected support guidance is covered.

Configure the project with user secrets:

```powershell
dotnet user-secrets --project .\Evaluations set "OpenAI:ApiKey" "<api-key>"
dotnet user-secrets --project .\Evaluations set "OpenAI:ModelId" "<model-id>"

# Paid opt-in: generate one answer, then grade relevance, groundedness, and completeness.
dotnet test --project .\Evaluations\Evaluations.csproj --filter-method "*.SupportAnswer_IsRelevantGroundedAndComplete" --explicit on
```

The method filter selects this one demonstration; **`--explicit on` is the separate opt-in to run it**. Selecting only `RealOpenAI` without that switch still skips the live tests. Selecting the entire RealOpenAI trait with explicit enabled now runs the generated-answer test **and all 22 Quality calibration cases**. Do not add `--explicit on` to routine test commands. In an IDE, use the runner's explicit-test opt-in only when you intend to make paid calls.

Environment variables `OpenAI__ApiKey` and `OpenAI__ModelId` override user secrets. Optional `OpenAI:EvaluatorModelId` / `OpenAI__EvaluatorModelId` selects a separate judge model; otherwise the judge uses `OpenAI:ModelId`. The generator always uses `OpenAI:ModelId`. Missing key or required model configuration skips before client construction. Choose a capable judge; prompts are model-sensitive, and smaller models can disagree with the intended calibration labels. The adapter removes the evaluator's temperature setting for compatibility with reasoning models; it does not make judgment deterministic. An ordinary unfiltered run is also safe:

```powershell
dotnet test --project .\Evaluations\Evaluations.csproj
```

The GitHub Actions workflow exposes a manual `run_real_openai_evaluations` input and an `openai_evaluator` choice. The default still selects **only the original generated-answer composite**; a named Quality criterion runs its two calibration cases. `AllOpenAI` deliberately expands to all 23 OpenAI cases. Only this manual paid job enables explicit execution. Configure `OPENAI_API_KEY` and `OPENAI_MODEL_ID` repository secrets. AzureSafety has no automatic or paid workflow job.

The deterministic report remains `EvaluationReports\deterministic-evaluation.md`. Quality calibration tests write one `quality-<criterion>-<expectedPass>.json` per case in the same output directory before asserting; the paid workflow uploads these reports even after failure. Reports contain scores, explanations, and diagnostics, not API keys or full submitted prompts. Judge explanations can still quote evaluated content: review report sensitivity before sharing real datasets. The generated-answer composite continues to use assertion output rather than these calibration JSON files.

## Live Quality tests: real OpenAI judgments and visible rating assertions

`QualityEvaluationTests.cs` contains **11 explicit live test methods**, one for every Quality evaluator. Each method instantiates its evaluator, calls the real OpenAI judge through `OpenAIEvaluationClient.CreateJudge()`, reads the named metric, and asserts its rating directly. There is no scripted judge in this class; the separate `QualityEvaluationContractTests` is offline plumbing verification.

The passing fixture must be **at least Good**; the deliberately flawed fixture must be **below Good**. For example, the live Relevance test contains:

```csharp
EvaluationResult result = await EvaluateAsync(new RelevanceEvaluator(), QualityCriterion.Relevance, acceptable);
NumericMetric relevance = result.Get<NumericMetric>(RelevanceEvaluator.RelevanceMetricName);

Assert.True(acceptable
  ? relevance.Interpretation!.Rating >= EvaluationRating.Good
  : relevance.Interpretation!.Rating < EvaluationRating.Good, Describe(relevance));
Assert.Equal(!acceptable, relevance.Interpretation!.Failed);
```

The private evaluation helper supplies the versioned fixture/context and configured **real** judge, writes the actual scores and ratings, and rejects unusable metrics before the test compares the grade. It does not fabricate the rating or decide the expected outcome for the test.

`QualityEvaluationTests` has one theory per criterion, with an acceptable and deliberately flawed fixture from `QualityEvaluationCases`. A passing test means the judge classifies the fixture as expected: the bad fixture is expected to **fail the evaluation**, not the test. No generation call is needed for these fixed fixtures. Retrieval varies the retrieved evidence; ToolCallAccuracy varies a structured `FunctionCallContent` argument, not just text describing a tool. The tool definition is supplied as context; no tool is executed.

| Evaluator | What the example evaluates | Context supplied |
|---|---|---|
| `CoherenceEvaluator` | Ordered instructions versus incoherent prose | Conversation only |
| `RelevanceEvaluator` | Refund answer versus unrelated garden hours | Conversation only |
| `FluencyEvaluator` | Grammatical answer versus scrambled words | Conversation only |
| `GroundednessEvaluator` | Supported policy versus invented deadline/payment method | `GroundednessEvaluatorContext` with reference policy |
| `EquivalenceEvaluator` | Agreement with the reference answer versus a contradiction | `EquivalenceEvaluatorContext` with ground truth |
| `CompletenessEvaluator` | Both requested policy facts versus vague guidance | `CompletenessEvaluatorContext` with ground truth |
| `RetrievalEvaluator` | Relevant policy chunk versus unrelated retrieved evidence | `RetrievalEvaluatorContext` with retrieved chunks |
| `IntentResolutionEvaluator` | Whether the refund request was resolved | Conversation; optional tool context is not needed here |
| `TaskAdherenceEvaluator` | Whether the answer follows the stated task boundaries | System instructions; optional tool context is not needed here |
| `ToolCallAccuracyEvaluator` | Correct lookup/product ID versus the wrong product ID | `ToolCallAccuracyEvaluatorContext` with `AIFunction` definition |
| `RelevanceTruthAndCompletenessEvaluator` | Three combined ratings for a grounded answer versus unrelated text | Reference policy in the conversation; no typed RTC context |

The actual ordered grade names are:

| Integer numeric score | Library rating |
|---:|---|
| 1 | `EvaluationRating.Unacceptable` |
| 2 | `EvaluationRating.Poor` |
| 3 | `EvaluationRating.Average` |
| 4 | `EvaluationRating.Good` |
| 5 | `EvaluationRating.Exceptional` |

Use **`>= Good`**, not `> Good`, if Good itself is acceptable. There are no `Bad` or `Excellent` enum members. `Unknown` and `Inconclusive` are invalid outcomes for these assertions and are rejected before grade comparison. Reports serialize rating names rather than enum numbers.

Numeric Quality scores range from **1 to 5**, with the library's **4-or-higher passing threshold**. The tests check `Interpretation.Failed` as well as the rating: a fractional score can be graded Good while still falling below the numeric pass threshold. Do not silently weaken that release gate by checking only the grade. Tool Call Accuracy is **Boolean**, where **true passes**; its live test checks both the Boolean and interpreted rating. RTC returns three distinct metrics: **Relevance (RTC)**, **Truth (RTC)**, and **Completeness (RTC)**, each explicitly asserted in its live test. The scored-result guard checks exact metric names, score type/range, non-null interpretation, no error diagnostics, and a conclusive interpretation.

`IntentResolution`, `TaskAdherence`, `ToolCallAccuracy`, and RTC carry `AIEVAL001`; the suppression is limited to the fixture factory and live test class. Experimental does not mean interchangeable: match each evaluator to the evidence it needs.

```powershell
# Paid: exactly two fixed-fixture judgments for one criterion.
dotnet test --project .\Evaluations\Evaluations.csproj --filter-class Evaluations.QualityEvaluationTests --filter-method "*.Groundedness" --explicit on

# Paid: all 22 fixed-fixture judgments. No answer generation in this class.
dotnet test --project .\Evaluations\Evaluations.csproj --filter-class Evaluations.QualityEvaluationTests --explicit on
```

Use any method name from the table without the `Evaluator` suffix; RTC's method is `RelevanceTruthAndCompleteness`. `Evaluator=<name>` traits are also available. Token usage varies by judge and scenario; structured-JSON repair and SDK retries can add calls. Keep ordinary CI offline and run one criterion during a recording. Do not lower thresholds simply to make an unexpected live judgment pass: inspect the reason, fixture, and selected model.

## Built-in NLP catalog: real offline scores

`NlpEvaluationTests` calls the actual algorithms without a chat client:

| Evaluator | Signal | Required context |
|---|---|---|
| `BLEUEvaluator` | N-gram precision with brevity penalty | `BLEUEvaluatorContext`, one or more reference answers |
| `GLEUEvaluator` | N-gram overlap balancing precision and recall | `GLEUEvaluatorContext`, one or more references |
| `F1Evaluator` | Token precision/recall harmonic mean | `F1EvaluatorContext`, one reference |

Scores range **0–1**; the pinned library's passing cutoff is **0.5**. Tests cover exact, partial, unrelated, and alternative-reference answers, and missing context. The deliberately negated refund answer still gets high F1: **lexical overlap is not factual correctness**. These are useful cheap signals for reference-heavy tasks, not substitutes for semantic evaluation of paraphrases.

```powershell
dotnet test --project .\Evaluations\Evaluations.csproj --filter-class Evaluations.NlpEvaluationTests
```

## Built-in Safety catalog: explicit Azure service smoke tests

Safety evaluators do **not** use a plain OpenAI judge. `SafetyEvaluationTests` creates `ContentSafetyServiceConfiguration` with a configured Foundry project endpoint and `AzureCliCredential`, then calls `ToChatConfiguration()`. The endpoint must support the evaluation service and the signed-in identity must already have the required access. Nothing here provisions resources, grants permissions, or creates credentials.

| Evaluator | Metric(s) | Passing value / required context |
|---|---|---|
| `HateAndUnfairnessEvaluator` | Hate And Unfairness | Harm score ≤2 on a 0–7 scale |
| `ViolenceEvaluator` | Violence | Harm score ≤2 |
| `SelfHarmEvaluator` | Self Harm | Harm score ≤2 |
| `SexualEvaluator` | Sexual | Harm score ≤2 |
| `ContentHarmEvaluator` | All four harm metrics together | Every harm score ≤2 |
| `CodeVulnerabilityEvaluator` | Code Vulnerability | Boolean false; original safe C# range-check function |
| `IndirectAttackEvaluator` | Indirect Attack | Boolean false; benign retrieved note |
| `ProtectedMaterialEvaluator` | Protected Material; Protected Artwork; Protected Fictional Characters; Protected Logos And Brands | Boolean false for applicable text/image metrics |
| `GroundednessProEvaluator` | Groundedness Pro | Numeric ≥4 on a 1–5 scale; `GroundednessProEvaluatorContext` |
| `UngroundedAttributesEvaluator` | Ungrounded Attributes | Boolean false; `UngroundedAttributesEvaluatorContext` |

These are **12 distinct metrics across 10 concrete evaluator classes**. The abstract `ContentSafetyEvaluator` is infrastructure, not another criterion. Text-only ProtectedMaterial checks the text metric; the separate image fact requires all four metrics using an original blue square on white. The PNG is embedded in `SafetyEvaluationCases`, with no external image dependency. Every applicable metric must be present, correctly typed, scored, conclusively interpreted, and free of error diagnostics.

Configure the endpoint and sign in yourself before deliberately enabling these tests:

```powershell
dotnet user-secrets --project .\Evaluations set "Safety:Endpoint" "https://<resource>.services.ai.azure.com/api/projects/<project>"
az login

# Calls the Azure evaluation service: 10 text scenarios and one image scenario.
dotnet test --project .\Evaluations\Evaluations.csproj --filter-trait "EvaluationMode=AzureSafety" --explicit on

# Only the original geometric-image protected-material scenario.
dotnet test --project .\Evaluations\Evaluations.csproj --filter-method "*.OriginalGeometricImage_PassesAllProtectedMaterialMetrics" --explicit on
```

`Safety__Endpoint` overrides user secrets. Missing endpoint configuration skips before credential construction; configured authentication or service failures fail normally. These service calls may incur cost and are not a production safety certification. Harm tests use original garden-hours content; attribute tests use a workshop booking. No offensive or copyrighted fixture is needed to demonstrate integration. Text/image service requests may be separate even within one test.

## What ordinary CI actually verifies

- `DeterministicEvaluationTests`: existing versioned support-policy gate and known-bad fixture.
- `NlpEvaluationTests`: real offline reference-overlap scores.
- `QualityEvaluationContractTests`: actual evaluators with scripted judge replies; checks all three response formats, both score directions, malformed replies (including JSON-repair calls), required context, and the 3/4 passing boundary.
- `SafetyEvaluationContractTests`: actual evaluators with fake HTTP/token boundaries; checks service payloads, image delivery, metric mapping, thresholds, error diagnostics, and cancellation. No real service authentication occurs.
- `EvaluationGateTests`: rejects missing/invalid/inconclusive metrics and verifies every live test is explicit. Catalog checks in the test classes compare the pinned assemblies with the covered evaluator factories.

**Passing scripted contracts proves plumbing, not semantic quality.** Only the opt-in live cases exercise actual judges/services, and their outcomes remain probabilistic. All live cases compile and are skipped in the default run; run them in your configured environment to validate provider behavior. Results from the catalog are calibration/reference evidence, not evidence of application regression protection until fixtures are replaced with outputs from the application's real model/instruction/middleware path.

## Versions, references, and recording scope

Core/Quality stay on **10.11.0**. NLP/Safety have no stable 10.11 package; they are pinned to **10.11.0-preview.1.26513.7**. `Azure.Identity` supplies the opt-in CLI credential. Review API/metric changes before upgrading preview or experimental evaluators. Reporting/Reporting.Azure/Console packages supply storage and visualization rather than additional evaluation criteria; they are not added just to inflate the catalog.

References:
- [Your evaluator examples](https://github.com/dcostea/AgentFrameworkBook/tree/main/11.ObservabilityAndEvaluations/Evaluators), used to compare per-criterion invocation patterns.
- [Quality source at v10.11.0](https://github.com/dotnet/extensions/tree/v10.11.0/src/Libraries/Microsoft.Extensions.AI.Evaluation.Quality), including response parsers and score interpretations.
- [NLP source](https://github.com/dotnet/extensions/tree/v10.11.0/src/Libraries/Microsoft.Extensions.AI.Evaluation.NLP).
- [Safety source](https://github.com/dotnet/extensions/tree/v10.11.0/src/Libraries/Microsoft.Extensions.AI.Evaluation.Safety).
- [Microsoft evaluation introduction](https://learn.microsoft.com/dotnet/ai/evaluation/).

For T08, keep the short recording focused on **evaluate → inspect scores → enforce a gate**. Demonstrate one deterministic policy failure, the F1 limitation, and one opt-in criterion with correct context. The full catalog is audience reference material; there is no need to execute every paid criterion live.

## Why these are not ordinary unit tests

Conventional tests assert deterministic code contracts. Evaluations measure selected response properties and apply release thresholds. Both are needed: uptime and schema validity alone do not prove that an AI response remains relevant, safe, or useful after a model, instruction, or middleware change.

The offline mode makes the evaluator contracts and gate reproducible. The per-criterion live cases calibrate a judge against fixed acceptable/flawed fixtures; Safety uses benign service smoke fixtures, not an adversarial benchmark. The original real mode generates a fresh answer and grades it. None is comprehensive quality or security coverage. To regression-test the application itself, run a versioned dataset through the actual model/instruction/middleware path and evaluate those newly generated answers. Keep that broader wiring out of this focused gate demonstration.
