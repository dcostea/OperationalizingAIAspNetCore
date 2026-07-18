# Token Budget Aware Control Sample

This sample is a complete **.NET 10 ASP.NET Core Web API** that demonstrates **token-based admission control** as `IChatClient` middleware, with two independent `429` sources:

1. **Client** — a `UseTokenBudget` middleware in the `IChatClient` pipeline estimates the token cost of every call and throttles outbound calls *before* the provider is ever invoked.
2. **Provider** — the fake downstream provider still enforces its own tokens-per-minute quota and returns `429` from *inside* the call, in case the two quotas ever drift out of sync.

It uses `IChatClient` from `Microsoft.Extensions.AI`. The chat client behavior comes from the reusable `FakeChatClientKit`, and the token-budget strategy comes from the shared `ChatClientMiddleware` project — the same pattern used by the Timeout/Retry/CircuitBreaker/RateLimiting samples in this repository, so the sample works without a real LLM provider.

## Why token-aware, not just request-aware

Providers often enforce tokens per minute, not just requests per minute. A single giant prompt can consume the same quota as many small requests, so counting *requests* is not the same as metering *tokens*. This sample estimates token usage before a call and rejects locally once the per-window token budget is spent — closer to how the provider actually meters you.

## What is included

- `FakeChatClient` configured for the `TokenRateLimited` scenario via `appsettings.json`
- `ChatClientMiddleware.UseTokenBudget(...)` — a pure `IChatClient` middleware backed by `System.Threading.RateLimiting.FixedWindowRateLimiter`, where each call acquires a number of permits equal to its *estimated token cost* instead of a flat `1`
- `RateLimitRejectedException` — thrown when the local token budget is exhausted, so the provider is never called
- one `POST /chat` endpoint
- `GET /stats` endpoint for the provider counters
- a PowerShell demo script in `stress.ps1`

## Behavior

### Client-side `429`

`UseTokenBudget` wraps the `IChatClient` pipeline and enforces a **200-token budget per 20-second window**. Every call is estimated as `(prompt characters / 4) + ReservedOutputTokens` before it is sent — the exact completion size is unknown until the provider responds, so a fixed reservation acts as a safety margin. If the estimate alone exceeds the *entire* budget, the request is rejected immediately without ever touching the limiter, since it could never fit even in a freshly reset window. Otherwise, the middleware acquires that many permits from the limiter and only calls the inner client if they were granted:

```csharp
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  ClientTokenBudgetOptions options = services.GetRequiredService<ClientTokenBudgetOptions>();

  return innerChatClient
	.AsBuilder()
	  .UseTokenBudget(options.TokensPerWindow, options.Window, options.ReservedOutputTokens, options.QueueLimit, tokenBudgetLogger)
	.Build();
});
```

### Provider `429`

The fake provider independently enforces `TokenLimit=200` estimated tokens per **20-second window** (`TokenEvaluationWindow`). In this sample the client budget is deliberately aligned with the provider's own quota, so the provider is expected to **never** return a `429` — the client middleware always throttles first. If you deliberately misalign the two, you can still trigger a provider-side `429` and see both failure paths side by side.

## Configuration

All knobs live in `appsettings.json`:

```json
{
  "FakeChatClient": {
	"Scenario": "TokenRateLimited",
	"LatencyMs": 100,
	"RequestLimitPerMinute": 30,
	"RequestEvaluationWindowSeconds": 10,
	"TokenLimit": 200,
	"TokenEvaluationWindow": "00:00:20"
  },
  "ClientTokenBudget": {
	"TokensPerWindow": 200,
	"Window": "00:00:20",
	"ReservedOutputTokens": 32,
	"QueueLimit": 0
  }
}
```

`QueueLimit: 0` means fail fast: a clear `429` instead of hidden queueing. `ReservedOutputTokens` is a conservative safety margin reserved for the completion, since its real size is unknown until the provider responds.

## Run the sample

```bash
dotnet run
```

The app listens on `https://localhost:49482` and opens the Scalar UI at `/scalar`.

## Try it manually

```bash
curl -k -X POST https://localhost:49482/chat \
  -H "Content-Type: application/json" \
  -d '{"message":"Explain token budgets."}'
```

Check counters:

```bash
curl -k https://localhost:49482/stats
```

## Run the demo

For a repeatable demo, use `stress.ps1` from Developer PowerShell in Visual Studio:

```powershell
.\TokenBudgetAwareControl\stress.ps1
```

The script runs two demos:

- **Demo 1** — a burst of 8 short, equally-sized prompts. The first few pass the client-side token budget and succeed, the rest are rejected locally once the 200-token window is spent, without ever reaching the provider.
- **Demo 2** — a single oversized prompt whose estimated cost alone exceeds the entire 200-token budget. It is rejected immediately, before the limiter is even consulted, because it could never fit even in a freshly reset window.

## What to observe

- The app console logs make the source of every `429` explicit: `[HTTP REQUEST N] [200 OK] Completed`, `[HTTP REQUEST N] [429 Too Many Requests] Rejected locally` (client), and `[HTTP REQUEST N] [429 Too Many Requests] Rejected by provider` (downstream).
- Client-side rejections tell you exactly how long to wait: the JSON body includes a `retryAfterSeconds` field, and the same value is echoed as a `Retry-After` HTTP header, both computed from the limiter's own lease metadata. It is `null` when the request could never fit the budget at all, even in a freshly reset window — waiting will not help, the prompt itself needs to shrink.
- Short prompts pass more often than large prompts, because the limiter meters *estimated token cost*, not request count.
- `/stats` proves the client middleware is doing its job: `TokenRateLimitedCalls` (the provider's own counter) stays at **0** because the provider never sees more estimated token volume than it would accept.

For the cleanest classroom demo, restart the app (or wait for the 20-second window to reset) before each demo so the window starts fresh.

## Teaching angle

This sample is useful because it proves a key lesson clearly:

- **request-count limiting is incomplete** — a single giant prompt can consume the same quota as many small ones, so protecting a provider means metering the thing it actually meters: tokens.
- **admission control can act on a call's estimated size, not just its arrival rate** — the same `FixedWindowRateLimiter` used for request-count throttling in the `RateLimiting` sample can enforce a *token* budget instead, simply by acquiring a variable number of permits per call.
- **oversized requests deserve a fast, clear rejection** — a request that could never fit the budget is rejected before it ever touches the limiter, rather than being queued or throwing an opaque limiter exception.
