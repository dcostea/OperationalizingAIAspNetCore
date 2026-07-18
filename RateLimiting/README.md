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

`UseRateLimiter` wraps the `IChatClient` pipeline and enforces **5 requests every 10 seconds**. Once the local budget is spent, the middleware throws `RateLimitRejectedException` **without ever calling the inner client** — the provider is not contacted. The pipeline is composed the same way as the other samples in this repository:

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

The fake provider independently enforces `RequestLimitPerMinute=30` evaluated in **10-second windows**, which works out to **5 requests per window**. In this sample the client budget is deliberately aligned with the provider's own quota, so the provider is expected to **never** return a `429` — the client middleware always throttles first. If you deliberately misalign the two (see `stress.ps1`), you can still trigger a provider-side `429` and see both failure paths side by side.

## Configuration

All knobs live in `appsettings.json`:

```json
{
  "FakeChatClient": {
	"Scenario": "RequestRateLimited",
	"LatencyMs": 100,
	"RequestLimitPerMinute": 30,
	"RequestEvaluationWindowSeconds": 10
  },
  "ClientRateLimiter": {
	"PermitLimit": 5,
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

The script sends a burst of 8 sequential requests inside one 10-second window:

- requests `1-5` -> `[200 OK]` (accepted by the client middleware, provider called and succeeds)
- requests `6-8` -> `429` (rejected by the **client** middleware, provider never called)

## What to observe

- The app console logs make the source of every `429` explicit: `[HTTP REQUEST N] [200 OK] Completed`, `[HTTP REQUEST N] [429 Too Many Requests] Rejected locally` (client), and `[HTTP REQUEST N] [429 Too Many Requests] Rejected by provider` (downstream).
- Client-side rejections include a `Retry-After` header computed from the limiter's own lease metadata.
- `/stats` proves the client middleware is doing its job: `RequestRateLimitedCalls` (the provider's own counter) stays at **0** because the provider never sees more traffic than it would accept.

For the cleanest classroom demo, restart the app before each burst so the window starts fresh.

## Teaching angle

This sample is useful because it proves a key lesson clearly:

- **not all `429`s come from the same place** — a client-side limiter protects the provider from your app, while a provider-side quota protects the provider from everyone, and
- **shaping outbound traffic to match a known provider quota avoids wasting calls that are guaranteed to fail** — the client middleware fails fast locally instead of paying the latency and cost of a round trip the provider was always going to reject.
