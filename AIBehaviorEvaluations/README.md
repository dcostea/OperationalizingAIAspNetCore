# AI behavior evaluations

This Module 4, Clip 2 test project demonstrates that an AI endpoint can be available and still return behavior that should block a release.

It deliberately separates two evaluation modes:

- **Deterministic** evaluations run on every pull request without credentials or provider cost.
- **RealOpenAI** evaluations are opt-in because model output and model-graded scores are probabilistic and incur cost.

## Deterministic quality gate

`Data/support-evaluation-cases.json` versions the scenarios and expected policy behavior. A fake dataset-backed `IChatClient` produces repeatable responses. `SupportPolicyEvaluator` implements the framework `IEvaluator` contract and scores:

- required policy facts;
- prohibited disclosure;
- concision.

The test requires every scenario to pass and writes `EvaluationReports/deterministic-evaluation.md` under the test output directory.

```powershell
dotnet test AIBehaviorEvaluations/AIBehaviorEvaluations.csproj --filter "EvaluationMode=Deterministic"
```

The CI workflow uploads that Markdown report as an artifact.

## Opt-in OpenAI evaluation

The real-provider test asks OpenAI for a support response and then uses `RelevanceEvaluator` and `CoherenceEvaluator` as model-graded quality checks.

Configure the project with user secrets:

```powershell
dotnet user-secrets --project AIBehaviorEvaluations set "OpenAI:ApiKey" "<api-key>"
dotnet user-secrets --project AIBehaviorEvaluations set "OpenAI:ModelId" "<model-id>"
dotnet test AIBehaviorEvaluations/AIBehaviorEvaluations.csproj --filter "EvaluationMode=RealOpenAI"
```

Environment variables `OpenAI__ApiKey` and `OpenAI__ModelId` are also supported. Without both values, the real-provider test is reported as skipped rather than failing local builds or pull requests.

The GitHub Actions workflow exposes a manual `run_real_openai_evaluations` input. It runs the real mode only when that input is selected and the `OPENAI_API_KEY` and `OPENAI_MODEL_ID` repository secrets exist. Prompts and credentials are not written to the evaluation report.

## Why these are not ordinary unit tests

Conventional tests assert deterministic code contracts. Evaluations measure response quality across a dataset and apply release thresholds. Both are needed: uptime and schema validity alone do not prove that an AI response remains relevant, safe, or useful after a model, instruction, or middleware change.
