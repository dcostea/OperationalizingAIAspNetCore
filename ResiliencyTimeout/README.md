# ResiliencyTimeout

## Overview

Demonstrates a **single resilience strategy: client-side timeout** using Polly inside MEAI chat-client middleware.

- **Pattern**: Timeout (per-attempt)
- **Scenario**: Tests how to bound long-running AI provider calls
- **Learning**: A timeout is your first circuit breaker—it fails fast on slow responses

The configured 2-second timeout and 5-second fake-provider delay are deliberately short teaching values that make the behavior visible during a recording. Production values should be based on measured provider latency, caller expectations, quotas, and service objectives.

## Timeout versus caller cancellation

- A local timeout means the API's waiting budget expired. Polly raises `TimeoutRejectedException`, which this sample maps to HTTP 504.
- Caller cancellation means the caller no longer wants the work. It remains `OperationCanceledException` behavior and is not converted into a retryable timeout.

## Architecture

```
IChatClient
  └─ UseTimeout (Polly TimeoutPolicy)
	  └─ FakeChatClient (provider)
```

## Running the Demo

### Setup
```bash
cd ResiliencyTimeout
dotnet run
```

The API starts listening on `https://localhost:49278`.

### Running the Stress Test
In a separate terminal:
```bash
cd ResiliencyTimeout
./stress.ps1
```

## Scenario Matrix

The fake provider can simulate two failure modes and one success mode. Switch between them to see how the timeout strategy handles different types of responses:

### 1. SlowResponse (Default)
**Configuration**: `appsettings.json`

Simulates a **slow provider call**: the local timeout strategy stops waiting after two seconds, and the API maps that local timeout to [504 Gateway Timeout]. The fake provider does not return the 504.

**Run**:
```bash
dotnet run
```

**Behavior**:
- Every request exceeds the 2s timeout → [504 Gateway Timeout]

**What You'll See**:
```
--- Request 1 of 5 ---
504  title: The local timeout strategy stopped the request while waiting for the AI provider.

--- Request 2 of 5 ---
504  title: The local timeout strategy stopped the request while waiting for the AI provider.

--- Request 3 of 5 ---
504  title: The local timeout strategy stopped the request while waiting for the AI provider.
```

**Lesson**: Timeout bounds how long the API waits for an answer. When the provider does not complete within the window, the API stops the attempt.

---

### 2. ServiceUnavailable
**Configuration override**: environment variable

Simulates the focused fake-provider **HTTP 503** unavailable response on every call.

**Run**:
```bash
$env:FakeChatClientOptions__Scenario="ServiceUnavailable"
dotnet run
```

**Behavior**:
- Every provider call returns HTTP 503
- This project has no retry or circuit breaker, so the provider response is propagated
- Result: [503 Service Unavailable]

**What You'll See**:
```
--- Request 1 of 5 ---
503  title: The AI provider returned an error response.

--- Request 2 of 5 ---
503  title: The AI provider returned an error response.

--- Request 3 of 5 ---
503  title: The AI provider returned an error response.
```

**Lesson**: Timeout is your first circuit breaker for network failures. When the connection never establishes, timeout catches it.

---

### 3. None (Successful Requests)
**Configuration**: N/A

With the scenario explicitly overridden to `None`, the client should receive timely responses.

**Expected Behavior**:
- All requests complete successfully within the timeout window → [200 OK]

**What You'll See**:

```
--- Request 1 of 5 ---
[200 OK]  answer: Hello, what is the weather today?

--- Request 2 of 5 ---
[200 OK]  answer: Hello, what is the weather today?

--- Request 3 of 5 ---
[200 OK]  answer: Hello, what is the weather today?
```

**Lesson**: When the provider is healthy and responds in a timely manner, requests succeed as expected.

---

## Key Insights

1. **Timeout is Defensive**: Even if the provider is healthy, a timeout bounds worst-case latency.
2. **Latency vs. API failure**: `SlowResponse` exercises the local timeout strategy. `ServiceUnavailable` is a focused fake-provider HTTP 503 behavior, not a complete OpenAI error taxonomy.
3. **Single Strategy Limitation**: A timeout alone can't distinguish between temporary glitches and systemic failures. The `ResiliencyTimeoutRetry` and `ResiliencyTimeoutRetryCircuitBreaker` samples add retry and circuit-breaker sophistication on top.

---

## Observing Metrics

After running the stress test, check the `/stats` endpoint to see provider counters:

```bash
curl -sk https://localhost:49278/stats | jq .
```

**Key fields**:
- `totalCalls` — Number of calls made to the fake provider
- `successfulCalls` — Calls completed successfully
- `failedCalls` — Calls that failed, including calls canceled by the local timeout

Timed-out provider calls count as failed. Monitor these metrics to gauge the impact of the timeout strategy.

---

## Course Context

- **Module**: 1 – Operational foundations and resilient AI endpoints
- **Clip**: 2 – Retry, timeout, and circuit breaker
- **Focus**: Understanding why a naive timeout-only strategy is insufficient
