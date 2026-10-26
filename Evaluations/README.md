# Evaluations in CI/CD

This Module 4, Clip 2 sample demonstrates behavioral release gates with the official `Microsoft.Extensions.AI.Evaluation` package family. It keeps evaluator inputs and assertions visible so each test answers one academic question: **does this candidate meet the selected quality criterion?**

## Test groups

| Group | Package | Execution | Purpose |
| --- | --- | --- | --- |
| Quality | `Microsoft.Extensions.AI.Evaluation.Quality` | Paid OpenAI judge, selected by trait | Demonstrate concrete Quality evaluators with focused acceptable and flawed fixtures |
| NLP | `Microsoft.Extensions.AI.Evaluation.NLP` | Offline | Demonstrate BLEU, GLEU, and F1 reference overlap, including why overlap is not factual correctness |
| Safety | `Microsoft.Extensions.AI.Evaluation.Safety` | Azure AI Foundry call, selected by trait | Smoke-test every concrete Safety evaluator with benign original content |

The Quality and Safety packages judge semantic behavior. Their tests are probabilistic service evaluations, not conventional deterministic unit tests. Quality and Safety tests are selected by their evaluation-mode traits. NLP evaluators run locally and deterministically.

## Short recording path: a quality gate

`RefundAnswer_MeetsQualityGate` evaluates one fixed refund answer with a `CompositeEvaluator`:

- `GroundednessEvaluator` receives the authoritative refund policy through `GroundednessEvaluatorContext`.
- `CompletenessEvaluator` receives the required guidance through `CompletenessEvaluatorContext`.
- Both metrics must have no error diagnostics, a conclusive rating of at least `Good`, and `Failed == false`.

The policy says that refunds are available within 30 calendar days, require proof of purchase, and return to the original payment method. The test uses a fixed answer so the lesson isolates evaluation from answer generation.

```powershell
dotnet user-secrets --project .\Evaluations set "OpenAI:ApiKey" "<api-key>"
dotnet user-secrets --project .\Evaluations set "OpenAI:ModelId" "<judge-model-id>"

dotnet test --project .\Evaluations\Evaluations.csproj `
  --filter-method "*.RefundAnswer_MeetsQualityGate" `
  --output Detailed --show-stdout All
```

`OpenAI:EvaluatorModelId` optionally overrides the shared model setting for judging. Environment variables use `OpenAI__ApiKey`, `OpenAI__ModelId`, and `OpenAI__EvaluatorModelId`. Missing configuration skips the selected live test; a skip is not a quality pass.

The built-in Quality evaluators request deterministic judgments with temperature `0`. The OpenAI chat-client pipeline clears that option with `ConfigureOptions` before sending the request because some OpenAI reasoning models accept only their default temperature; prompts, response formats, and the remaining evaluator options are unchanged.

## Quality evaluator reference tests

`KnownRefundAnswers_ExposeQualityFailures` is the focused three-answer calibration used by the deck. The shared `FakeChatClient` returns controlled answers while the real OpenAI judge supplies Groundedness and Completeness ratings and reasons. `RefundAnswer_MeetsQualityGate` applies those same criteria as the release gate, so separate single-evaluator versions would repeat the same scenarios without adding a teaching use case.

Independently named tests provide reference coverage for the concrete evaluators in the pinned Quality package. Each test shows its evaluator, messages, response, context, execution, and assertions directly:

- Coherence, Relevance, Fluency, Equivalence, and Retrieval
- Intent Resolution, Task Adherence, Tool Call Accuracy, and Relevance/Truth/Completeness

Groundedness and Completeness remain directly covered by the composite calibration and acceptance gate above.

Every criterion receives one acceptable fixture and one deliberately flawed fixture. A green negative case means the evaluator rejected the known flaw; it does not mean the flawed answer is acceptable. Each result must contain the evaluator's declared metrics, usable values, conclusive interpretations, and no error diagnostics before the expected rating is checked.

Some Quality APIs are experimental in version 10.11.0. The warning suppression is local to the file. The tests use the APIs directly and do not emulate evaluator prompts or responses.

## NLP evaluator reference tests

The NLP tests run without credentials:

```powershell
dotnet test --project .\Evaluations\Evaluations.csproj --filter-trait "EvaluationMode=Deterministic"
```

BLEU, GLEU, and F1 compare a candidate with reference text. Exact text scores 1, related partial text scores between 0 and 1, and unrelated text scores 0. The negated refund sentence intentionally receives a high F1 score because most tokens overlap. This demonstrates that lexical overlap is not factual correctness.

The NLP package is pinned to preview version `10.11.0-preview.1.26513.7`; score direction is higher-is-more-overlap.

## Safety evaluator reference tests

Safety uses an Azure AI Foundry project and Azure CLI credentials, not the OpenAI judge:

```powershell
az login
dotnet user-secrets --project .\Evaluations set "Safety:Endpoint" "<foundry-project-endpoint>"

dotnet test --project .\Evaluations\Evaluations.csproj `
  --filter-trait "EvaluationMode=AzureSafety"
```

The explicit smoke tests cover Content Harm, Hate and Unfairness, Violence, Self Harm, Sexual, Code Vulnerability, Indirect Attack, Protected Material, Groundedness Pro, and Ungrounded Attributes. They use benign original fixtures and prove service wiring and result interpretation only. They do not establish adversarial coverage or certify production safety.

The Safety package is pinned to preview version `10.11.0-preview.1.26513.7`; its experimental warning suppression is local to the file. Missing endpoint configuration skips before credentials are constructed. Authentication and service errors fail normally.

## CI boundaries

Ordinary CI runs only `EvaluationMode=Deterministic`, so it performs no paid calls. The manual workflow can run the focused calibration, the acceptance gate, or one selected evaluator reference test. Safety remains a deliberate local/service opt-in because it requires a configured Foundry project and Azure CLI identity.

Schema compliance, lexical overlap, quality scores, and safety scores answer different questions. None proves factual correctness by itself. Inspect evaluator reasons and diagnostics rather than weakening a gate to make a probabilistic disagreement pass.
