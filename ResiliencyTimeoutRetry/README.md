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
- With MaxRetryAttempts=2 and FailureProbability=0.5:
  - A request succeeds if ANY of the 3 attempts succeeds (probability ~87.5%)
  - A request fails with 502 only if all 3 attempts return 500 (probability ~12.5%)
- Exponential backoff: first retry delay 300ms, second 600ms

**What You'll See**:
```
--- Request 1 of 4 ---
200 OK  answer: Fake answer to: 'Hello, what is the weather today?'. Request 1 was accepted.

--- Request 2 of 4 ---
200 OK  answer: Fake answer to: 'Hello, what is the weather today?'. Request 2 was accepted.

--- Request 3 of 4 ---
502  title: The request failed - all retries exhausted.
```

**App Logs**:
```
[RETRY] Attempt #1 scheduled. Delay: 300ms. Reason: Transient failure
[RETRY] Attempt #2 scheduled. Delay: 600ms. Reason: Transient failure
[RETRIES EXHAUSTED] Chat request failed after 3 total attempts.
```

**Lesson**: Retry amplifies success probability. Even with 50% per-attempt failure, 3 attempts give ~87.5% success.

---

### 2. RequestTimeout
**Configuration**: `appsettings.RequestTimeout.json`

Simulates **server-side timeout**: FakeChatClient responds with HTTP 408 (Request Timeout) on every call.

**Run**:
```bash
$env:FakeChatClient__Scenario="RequestTimeout"
dotnet run
```

**Behavior**:
- 100% failure rate (every call returns 408)
- 408 is transient per `IsTransient()`, so retry engages
- All 3 attempts return 408 → 502 Bad Gateway
- No exponential backoff needed; all attempts fail immediately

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
[RETRY] Attempt #1 scheduled. Delay: 300ms. Reason: 408 Request Timeout (transient)
[RETRY] Attempt #2 scheduled. Delay: 600ms. Reason: 408 Request Timeout (transient)
[RETRIES EXHAUSTED] all 3 attempts returned 408.
```

**Lesson**: 408 is transient. Retry treats it the same as 500. But if the server is persistently timing out, retries won't help—you need circuit breaker (Module 3).

---

### 3. NoResponse
**Configuration**: `appsettings.NoResponse.json`

Simulates **network failure**: FakeChatClient returns status 0 (no HTTP response) on every call.

**Run**:
```bash
$env:FakeChatClient__Scenario="NoResponse"
dotnet run
```

**Behavior**:
- 100% failure rate (every call fails with status 0)
- Status 0 is transient per `IsTransient()`, so retry engages
- All 3 attempts fail with status 0 → 502 Bad Gateway

**What You'll See**:
```
--- Request 1 of 4 ---
502  title: The request failed - all retries exhausted.

--- Request 2 of 4 ---
502  title: The request failed - all retries exhausted.
```

**App Logs**:
```
[RETRY] Attempt #1 scheduled. Delay: 300ms. Reason: Network failure (status 0, transient)
[RETRY] Attempt #2 scheduled. Delay: 600ms. Reason: Network failure (status 0, transient)
[RETRIES EXHAUSTED] all 3 attempts failed with status 0.
```

**Lesson**: Network failures (status 0) are transient. Retrying gives the network a chance to recover. But if the network is down for 2+ seconds, retries won't help—you need fallback (Module 3).

---

## Key Insights

1. **Retry Amplifies Success**: For transient, recoverable faults (500, 408, status 0), retry increases overall reliability.
2. **Exponential Backoff**: Delays grow (300ms, 600ms) to avoid thundering herd and give the provider time to recover.
3. **Timeout + Retry**: Each attempt is bounded by a timeout. If one attempt takes >2s, the next one is retried.
4. **All Transients Are Equal**: Per `IsTransient()`, 500, 408, and 0 are treated identically by retry logic—there's no special case.

---

## Observing Metrics

After running the stress test, check the `/stats` endpoint:

```bash
curl -sk https://localhost:49280/stats | jq .
```

**Key fields**:
- `totalCalls` — Total provider calls across all logical requests (will be > # of logical requests due to retries)
- `successfulCalls` — Logical requests that eventually succeeded
- `transientServerErrorCalls` — Individual 500 responses
- `inFlight` — Currently processing calls

**Example**:
- 4 logical requests (stress.ps1 sends 4)
- 8 total provider calls (some requests retried)
- 3 successful logical requests, 1 exhausted

---

## Course Context

- **Module**: 1 – Operational foundations and resilient AI endpoints
- **Clip**: 2 – Retry, timeout, and circuit breaker
- **Focus**: Building on timeout with retry strategy; understanding exponential backoff and transient fault handling
