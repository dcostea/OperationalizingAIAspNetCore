# ASP.NET Core Rate Limiting

## Course context

Module 2, Clip 1 contributes to T03 by teaching one concept: reject excess incoming requests before they consume provider work. The intentional comparison is **provider rejection versus API admission control**, not a complete production pipeline.

Use **Scalar and the existing Serilog console logs** for the main demonstration:

1. Call the unprotected endpoint until the provider rejects a request.
2. Apply the shared fixed-window policy to reject excess requests before the handler runs.

The fake provider needs no credentials. `IChatClient` and `AddChatClient` remain unchanged; admission control belongs to ASP.NET Core middleware, not an additional MEAI pipeline.

## Endpoints

| Endpoint | Behavior |
| --- | --- |
| `POST /chat/unprotected` | Each valid chat request reaches the provider. Provider 429 responses have `source: provider`. |
| `POST /chat/protected` | Allows three requests per ten-second window, shared across callers in this API process. Excess requests have `source: api`. |

## Main demonstration: Scalar

Start the `RateLimiting` launch profile in Visual Studio, or run from the repository root:

```powershell
dotnet run --project RateLimiting
```

Open Scalar at `https://localhost:49480/scalar` (using a trusted development certificate) or `http://localhost:49481/scalar`. Keep the application's console logs visible. Use the checked-in `appsettings.json`, with no overrides or other callers. Restart the API before the walkthrough to clear earlier activity.

### 1. Observe provider rejection

1. Expand `POST /chat/unprotected` and set the body to `{"message":"Explain rate limiting."}`.
2. Send six requests promptly, completing the sequence within ten seconds. The first five return `200`; the sixth returns Problem Details with `429` and `source: provider`.
3. Inspect the final response and logs: an `[HTTP REQUEST #...]` entry is followed by `Rejected by provider`. The request reached the handler and attempted provider work.

The configured provider rate is 30 requests per minute, evaluated in ten-second windows: this fake allows five requests per window. It starts its window with the first provider call. This is a teaching simulation, not an exact reproduction of OpenAI's rate-limit implementation.

### 2. Observe API rejection

1. Stop sending requests for at least eleven seconds so the provider allowance recovers.
2. Expand `POST /chat/protected` with the same body. Send four requests within one ten-second API window. On this first protected sequence, the first three return `200`; the fourth returns Problem Details with `429` and `source: api`.
3. Inspect the response's `Retry-After` header. The middleware forwards the limiter's retry estimate, rounded up to whole seconds; it is not a guarantee that the next request will succeed.
4. Inspect `[API RATE LIMIT] Request was rejected before the endpoint ran`. Unlike provider rejection, this request has no handler `[HTTP REQUEST #...]` entry: the provider was not called.

**Reset and timing:** explain the code before sending each short sequence, then inspect the final response. If a window rolls over during clicking, the next request may succeed; do not present that as a failed limiter. Restart and repeat promptly. For a clean repeat of the protected sequence, restart the API so its first protected request starts a fresh limiter window.

The API and provider windows are independent. Fixed windows can admit bursts on either side of a boundary, and the unprotected route still consumes provider allowance. Consequently, even an API-admitted request can receive a provider 429. This sample reduces provider-bound traffic; it does not synchronize with or guarantee compliance with provider quotas.

## Configuration

```json
"RateLimitingOptions": {
  "PermitLimit": 3,
	"Window": "00:00:10"
}
```

`RequireRateLimiting("api-fixed-window")` applies this named policy only to the protected route. The request counter in `ChatAsync` counts handler executions, not all incoming HTTP requests.

## Teaching boundary

Keep the shared limit, simple responses, Serilog, and Scalar. Do not add libraries, broad option validation, or production abstractions to this lesson.

- **Per-caller throttling** is a deferred part of the broader course objective, not implemented here. All callers share one allowance; this does not demonstrate per-caller fairness. Do not substitute an untrusted client-ID header for authenticated identity.
- **Authentication and distributed rate-limit state** require separate treatment. Each API instance has its own limiter; this is not a deployment-wide quota.
- **Retries, timeouts, and circuit breakers** belong to the resilience lessons.
- **Caching, token budgets, telemetry, and provider switching** belong to their dedicated samples. A request-count limit is not a token-spend budget.

Focused integration tests in `SharedBehavior.Tests/RateLimitingTests.cs` inspect the fake provider's counters internally to prove that API rejection avoids provider calls. The live demonstration uses only responses and Serilog logs.
