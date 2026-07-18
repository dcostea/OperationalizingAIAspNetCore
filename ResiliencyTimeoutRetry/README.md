# ResiliencyTimeoutRetry

## Overview

Demonstrates **retry + timeout** resilience strategies using Polly inside MEAI chat-client middleware.

- **Pattern**: Retry + Timeout (exponential backoff with per-attempt timeout)
- **Scenario**: Tests how to recover from transient provider failures
- **Learning**: Retry catches transient faults; timeout bounds each attempt

## Architecture

```
IChatClient
  └─ UseRetry (Polly RetryPolicy)
	  └─ UseTimeout (Polly TimeoutPolicy)
		  └─ FakeChatClient (provider)
```

**Pipeline**: Retry (outermost) → Timeout → Provider (innermost)

The retry layer wraps the timeout layer, so each timed-out attempt is retried like a transient server error.

## Running the Demo

### Setup
```bash
cd ResiliencyTimeoutRetry
dotnet run
```

The API starts listening on `https://localhost:49280`.

### Running the Stress Test
In a separate terminal:
```bash
cd ResiliencyTimeoutRetry
./stress.ps1
```

## Scenario Matrix

The fake provider can simulate three transient failure modes. Switch between them to see how retry + timeout handles different scenarios:

### 1. RandomServerError (Default)
**Configuration**: `appsettings.json`

Simulates **transient 500 errors**: FakeChatClient returns HTTP 500 with 50% probability.

**Run**:
```bash
dotnet run
```

**Behavior**:
- Up to 3 provider calls per logical request (original + 2 retries)
- With MaxRetryAttempts=2 and Randomness=0.5:
  - A request succeeds if ANY of the 3 attempts succeeds (probability ~87.5%)
  - A request fails with 502 only if all 3 attempts return 500 (probability ~12.5%)
- Exponential backoff: first retry delay 300ms, second 600ms

**What You'll See**:
```
--- Request 1 of 4 ---
[200 OK]  answer: [Primary provider] 'Hello, what is the weather today?' [Provider call 1 succeeded]

--- Request 2 of 4 ---
[200 OK]  answer: [Primary provider] 'Hello, what is the weather today?' [Provider call 2 succeeded]

--- Request 3 of 4 ---
502  title: The request failed - all retries exhausted.
```

**App Logs**:
```
[RETRY] Attempt #1 in 300 ms — Transient failure
[RETRY] Attempt #2 in 600 ms — Transient failure
[RETRIES EXHAUSTED] Chat request failed after 3 total attempts.
```

**Lesson**: Retry amplifies success probability. Even with 50% per-attempt failure, 3 attempts give ~87.5% success.

---

### 2. SlowResponse
**Configuration**: `appsettings.SlowResponse.json`

Simulates **server-side timeout**: FakeChatClient responds slowly, causing a timeout on every call.

**Run**:
```bash
$env:FakeChatClientOptions__Scenario="SlowResponse"
dotnet run
```

**Behavior**:
- 100% failure rate (every call times out)
- Timeout per attempt is 2s (2000ms). With 3 attempts, total request timeout is 6s.
- All 3 attempts time out → [502 Bad Gateway]

**What You'll See**:
```
--- Request 1 of 4 ---
502  title: The request failed - all retries exhausted.

--- Request 2 of 4 ---
502  title: The request failed - all retries exhausted.

--- Request 3 of 4 ---
502  title: The request failed - all retries exhausted.
```

**App Logs**:
```
[RETRY] Attempt #1 in 300 ms — Transient failure
[RETRY] Attempt #2 in 600 ms — Transient failure
[RETRIES EXHAUSTED] all 3 attempts timed out.
```

**Lesson**: Server took too long to respond. Retry won't help if the server is persistently slow—you need circuit breaker (Module 3).

---

### 3. ServiceUnavailable
**Configuration override**: environment variable

Simulates **network failure**: FakeChatClient returns status 0 (no HTTP response) on every call.

**Run**:
```bash
$env:FakeChatClientOptions__Scenario="ServiceUnavailable"
dotnet run
```

**Behavior**:
- 100% failure rate (every call fails with status 0)
- Status 0 is transient per `IsTransient()`, so retry engages
- All 3 attempts fail with status 0 → [502 Bad Gateway]

**What You'll See**:
```
--- Request 1 of 4 ---
502  title: The request failed - all retries exhausted.

--- Request 2 of 4 ---
502  title: The request failed - all retries exhausted.
```

**App Logs**:
```
[RETRY] Attempt #1 in 300 ms — Network failure (status 0, transient)
[RETRY] Attempt #2 in 600 ms — Network failure (status 0, transient)
[RETRIES EXHAUSTED] all 3 attempts failed with status 0.
```

**Lesson**: Network failures (status 0) are transient. Retrying gives the network a chance to recover. But if the network is down for 2+ seconds, retries won't help—you need fallback (Module 3).

---

## Key Insights

1. **Retry Amplifies Success**: For transient, recoverable faults (500, status 0), retry increases overall reliability.
2. **Exponential Backoff**: Delays grow (300ms, 600ms) to avoid thundering herd and give the provider time to recover.
3. **Timeout + Retry**: Each attempt is bounded by a timeout. If one attempt takes >2s, the next one is retried.
4. **All Transients Are Equal**: Per `IsTransient()`, 500 and 0 are treated identically by retry logic—there's no special case.

---

## Observing Metrics

After running the stress test, check the `/stats` endpoint:

```bash
curl -sk https://localhost:49280/stats | jq .
```

**Key fields**:
- `totalProviderCalls` — Total provider calls across all logical requests (will be > # of logical requests due to retries)
- `successfulProviderCalls` — Logical requests that eventually succeeded
- `failedProviderCalls` — Total failed calls (502 responses)

**Example**:
- 4 logical requests (stress.ps1 sends 4)
- 8 total provider calls (some requests retried)
- 3 successful logical requests, 1 exhausted

---

## Course Context

- **Module**: 1 – Operational foundations and resilient AI endpoints
- **Clip**: 2 – Retry, timeout, and circuit breaker
- **Focus**: Building on timeout with retry strategy; understanding exponential backoff and transient fault handling
