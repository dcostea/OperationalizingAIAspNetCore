# AI behavior evaluations

This Module 4, Clip 2 test project demonstrates that an AI endpoint can be available and still return behavior that should block a release.

It deliberately separates two evaluation modes:

- **Deterministic** evaluations run on every pull request without credentials or provider cost.
- **RealOpenAI** evaluations use `[Fact(Explicit = true)]` because model output and model-graded scores are probabilistic and incur cost. An ordinary run skips them even when credentials are configured.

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

The real-provider test asks OpenAI for a support response and uses one `CompositeEvaluator` to run three complementary model-graded checks concurrently:

- `RelevanceEvaluator` checks whether the answer addresses the customer question.
- `GroundednessEvaluator` receives `GroundednessEvaluatorContext` and checks the answer against the reference policy.
- `CompletenessEvaluator` receives `CompletenessEvaluatorContext` and checks whether the expected support guidance is covered.

Configure the project with user secrets:

```powershell
dotnet user-secrets --project .\Evaluations set "OpenAI:ApiKey" "<api-key>"
dotnet user-secrets --project .\Evaluations set "OpenAI:ModelId" "<model-id>"

# Paid opt-in: generate one answer, then grade relevance, groundedness, and completeness.
dotnet test --project .\Evaluations\Evaluations.csproj --filter-trait "EvaluationMode=RealOpenAI" --explicit on
```

The trait selects the test; **`--explicit on` is the separate opt-in to run it**. Selecting only `RealOpenAI` without that switch still skips it. Do not add `--explicit on` to routine test commands. In an IDE, use the runner's explicit-test opt-in only when you intend to make paid calls.

Environment variables `OpenAI__ApiKey` and `OpenAI__ModelId` override user secrets. Without both values, even an explicitly enabled run is reported as skipped before constructing the client. An ordinary unfiltered run is also safe:

```powershell
dotnet test --project .\Evaluations\Evaluations.csproj
```

The GitHub Actions workflow exposes a manual `run_real_openai_evaluations` input. Only its paid job uses `--explicit on`, and only when that input is selected. Configure the `OPENAI_API_KEY` and `OPENAI_MODEL_ID` repository secrets; without them, the test is reported as skipped before constructing the client. Prompts and credentials are not written to the deterministic evaluation report. The real test surfaces score explanations through assertion failures; it does not create the deterministic Markdown report.

## Why these are not ordinary unit tests

Conventional tests assert deterministic code contracts. Evaluations measure selected response properties and apply release thresholds. Both are needed: uptime and schema validity alone do not prove that an AI response remains relevant, safe, or useful after a model, instruction, or middleware change.

The fake mode makes the evaluator and gate reproducible. The opt-in real mode shows model-graded relevance, groundedness, and completeness for one generated answer; it is not comprehensive quality or security coverage. To regression-test the application itself, run a versioned dataset through the actual model/instruction/middleware path and evaluate those newly generated answers. Keep that broader wiring out of this focused gate demonstration.
