# Rate Limiting Sample

This sample is a complete **.NET 10 ASP.NET Core Web API** that demonstrates the **rate limiting pattern** as `IChatClient` middleware, with two independent `429` sources:

1. **Client** — a `UseRateLimiter` middleware in the `IChatClient` pipeline throttles outbound calls *before* the provider is ever invoked.
2. **Provider** — the fake downstream provider still enforces its own request quota and returns `429` from *inside* the call, in case the two quotas ever drift out of sync.

It uses `IChatClient` from `Microsoft.Extensions.AI`. The chat client behavior comes from the reusable `FakeChatClientKit`, and the rate-limiting strategy comes from the shared `ChatClientMiddleware` project — the same pattern used by the Timeout/Retry/CircuitBreaker samples in this repository, so the sample works without a real LLM provider.

## What is included

- `FakeChatClient` configured for the `RequestRateLimited` scenario via `appsettings.json`
- `ChatClientMiddleware.UseRateLimiter(...)` — a pure `IChatClient` middleware backed by `System.Threading.RateLimiting.FixedWindowRateLimiter`
- `RateLimitRejectedException` — thrown when the local budget is exhausted, so the provider is never called
- one `POST /chat` endpoint
- `GET /stats` endpoint for the provider counters
- a PowerShell demo script in `stress.ps1`

## Behavior

### Client-side `429`

`UseRateLimiter` wraps the `IChatClient` pipeline and enforces **8 requests every 10 seconds**. Once the local budget is spent, the middleware throws `RateLimitRejectedException` **without ever calling the inner client** — the provider is not contacted. The pipeline is composed the same way as the other samples in this repository:

```csharp
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  ClientRateLimiterOptions options = services.GetRequiredService<ClientRateLimiterOptions>();

  return innerChatClient
	.AsBuilder()
	  .UseRateLimiter(options.PermitLimit, options.Window, options.QueueLimit, rateLimiterLogger)
	.Build();
});
```

### Provider `429`

The fake provider independently enforces `RequestLimitPerMinute=30` evaluated in **10-second windows**, which works out to **5 requests per window**. The default local limit is deliberately higher at 8 requests so one burst exposes both failure paths. This mismatch is for demonstration only; in production, configure the local limit at or below the provider quota so excess traffic is rejected before it propagates downstream.

## Configuration

All knobs live in `appsettings.json`:

```json
{
	"FakeChatClientOptions": {
	"Scenario": "RequestRateLimited",
	"LatencyMs": 100,
	"RequestLimitPerMinute": 30,
	"RequestEvaluationWindowSeconds": 10
  },
	"RateLimiterOptions": {
	"PermitLimit": 8,
	"Window": "00:00:10",
	"QueueLimit": 0
  }
}
```

`QueueLimit: 0` means fail fast: a clear `429` instead of hidden queueing.

## Run the sample

```bash
dotnet run
```

The app listens on `https://localhost:49480` and opens the Scalar UI at `/scalar`.

## Try it manually

```bash
curl -k -X POST https://localhost:49480/chat \
  -H "Content-Type: application/json" \
  -d '{"message":"Explain rate limiting."}'
```

Check counters:

```bash
curl -k https://localhost:49480/stats
```

## Run the demo burst

For a repeatable demo, use `stress.ps1` from Developer PowerShell in Visual Studio:

```powershell
.\RateLimiting\stress.ps1
```

The script sends a burst of 10 sequential requests inside one 10-second window:

- requests `1-5` -> `[200 OK]` (accepted by the client middleware, provider called and succeeds)
- requests `6-8` -> `429` from the **provider** (accepted locally, then rejected downstream)
- requests `9-10` -> `429` from the **client** middleware (provider never called)

## What to observe

- The app console logs make the source of every `429` explicit: `[HTTP REQUEST N] [200 OK] Completed`, `[HTTP REQUEST N] [429 Too Many Requests] Rejected locally` (client), and `[HTTP REQUEST N] [429 Too Many Requests] Rejected by provider` (downstream).
- Client-side rejections include a `Retry-After` header based on the configured fixed window.
- `/stats` shows `TotalCalls = 8`, `SuccessfulCalls = 5`, and `FailedCalls = 3`; the two locally rejected requests never reach the provider.

For the cleanest classroom demo, restart the app before each burst so the window starts fresh.

## Teaching angle

This sample is useful because it proves a key lesson clearly:

- **not all `429`s come from the same place** — a client-side limiter protects the provider from your app, while a provider-side quota protects the provider from everyone, and
- **shaping outbound traffic at or below a known provider quota avoids wasting calls that are guaranteed to fail** — this demo intentionally violates that production rule so both rejection sources are observable in one run.
