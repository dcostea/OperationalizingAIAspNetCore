# Token Usage Accounting

This .NET 10 sample measures the drift between locally **estimated** tokens and the **actual** tokens the provider bills, using a small `IChatClient` middleware step.

Local cost controls (like the token budget in `TokenBudgetControl`) are enforced against a `characters / 4` estimate. The provider, however, bills the token counts produced by its real tokenizer. This sample makes that gap visible per call and cumulatively.

## Why a real provider

This project uses a real OpenAI chat client on purpose. The measured quantity here is the provider's actual `UsageDetails` — a fake provider would have to fabricate usage from the same `characters / 4` heuristic being evaluated, making the estimate-vs-actual comparison circular and the lesson meaningless.

## Pipeline

```text
Usage accounting
  -> OpenAI provider
```

`UseUsageAccounting`:

1. Estimates input tokens as `prompt characters / 4` before the call.
2. Reads `ChatResponse.Usage` reported by the provider after the call.
3. Logs the per-call estimate error and accumulates running totals in `UsageAccountingState`.
4. Warns and records the estimate only when the provider reports no usage.

## Setup

Configure the OpenAI credentials with user secrets:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "sk-..." --project TokenUsageAccounting
dotnet user-secrets set "OpenAI:ModelId" "gpt-4o-mini" --project TokenUsageAccounting
```

## Run the lesson

Start the API and open Scalar:

```powershell
dotnet run --project TokenUsageAccounting
```

1. Send a few prompts of different lengths to `POST /chat`. Each response includes the provider-reported usage, and the log shows the estimate, the actual counts, and the signed estimate error.
2. Call `GET /usage` to see the running totals: accounted calls, total estimated input tokens, total actual input/output tokens, and the cumulative input estimate error.
3. Notice how the error grows (or shrinks) with prompt style — code, non-English text, and punctuation-heavy prompts drift furthest from the `characters / 4` heuristic.

## Teaching boundaries

- The estimator stays deliberately naive (`characters / 4`); the point is observing the drift, not shipping an accurate tokenizer.
- No pricing table or currency conversion — token counts are the unit of account.
- Totals are process-local and reset on restart; durable metering belongs to observability, not this lesson.
