# Chat Token Budget Control

## Course context

Module 2, Clip 2 contributes to T03: admit provider-bound work using **estimated input plus an estimated output allowance**, rather than counting every HTTP request equally. The budget is shared across callers in this API process, not tracked per caller.

Keep the pipeline explicit: **token-budget middleware -> fake provider**.

## Main demonstration: Scalar

Run `dotnet run --project TokenBudgetControl` from the repository root, or start its Visual Studio profile. Open `https://localhost:49482/scalar` with a trusted development certificate, or `http://localhost:49483/scalar`. No provider credentials are needed. Keep the console logs visible and use the checked-in configuration with no other traffic.

### 1. Compare requests with different estimated costs

In `POST /chat`, first send `{"message":"1234"}`. The request reserves `1 + 5 = 6` estimated tokens: one input token plus a five-token estimated output allowance.

Restart the API, then send `{"message":"12345678901234567890"}`. This request reserves `5 + 5 = 10` estimated tokens. The comparison shows why token permits represent expected work more accurately than one permit per HTTP request. `EstimatedOutputTokens` is a reservation allowance, not an output cap; this sample does not override provider options or truncate the response.

### 2. Exhaust the token window

Restart the API to clear the reservations from step 1. Prepare the following values in Scalar's `message` field. Send the sequence promptly, within one 20-second window; inspect the logs after sending rather than pausing between requests.

| Request | Message | Expected evidence |
| --- | --- | --- |
| 1 | `11111111111111111111` | ADMITTED, reserving 10; `200` |
| 2 | `22222222222222222222` | ADMITTED, reserving 10; `200` |
| 3 | `33333333333333333333` | ADMITTED, reserving 10; `200` |
| 4 | `44444444444444444444` | API `429`, with no provider call |

Each 20-character prompt reserves `5 + 5 = 10` permits, so three fill the 30-token window. Repeating a prompt still requires a new reservation because caching is taught separately in the next project.

Inspect the final Problem Details title and `[CHAT TOKEN BUDGET]` rejection log. A single prompt whose estimate exceeds the entire window is also rejected before provider work because it can never fit.

If the window rolls over while clicking, a new prompt can succeed. Restart and repeat promptly; do not call that a limiter failure.

## Defaults and arithmetic

`TokenBudgetOptions` uses `TokensPerWindow = 30`, `Window = 00:00:20`, and `EstimatedOutputTokens = 5`.

For each text message, the estimator uses integer division by four, at least one token for nonblank text and zero for blank text. It sums those estimates and adds the configured estimated output allowance. Character division is a teaching approximation, **not** how real tokenizers split text.

## MEAI and teaching boundaries

- `EstimatedOutputTokens` reserves an output allowance for admission arithmetic. Actual output can exceed it. This sample deliberately does not set `ChatOptions.MaxOutputTokens`; provider output control is a separate concern.
- Reservations are not actual usage or currency. Unused output allowance and failed provider calls are not refunded before replenishment. Character estimates can undercount real tokens, so this is not a hard billing or provider-quota guarantee.
- Request-count limiting protects API admission; this weighted limiter controls estimated provider-bound work. Neither automatically synchronizes with a provider's independent quotas.
- Embeddings, summary calls elsewhere, and tool calls are outside this budget. All state is process-local.
- Response caching is demonstrated separately so cache hits cannot obscure whether each request acquires token permits.
