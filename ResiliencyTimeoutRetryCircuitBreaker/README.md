# ResiliencyTimeoutRetryCircuitBreaker

## Overview

Demonstrates **circuit breaker + retry + timeout** resilience strategies using Polly inside MEAI chat-client middleware.

- **Pattern**: Circuit Breaker + Retry + Timeout
- **Scenario**: Tests how to fail fast when a provider is persistently unhealthy
- **Learning**: Circuit breaker stops wasting retries on a broken provider

## Architecture

```
IChatClient
  └─ UseCircuitBreaker (Polly CircuitBreakerPolicy)
	  └─ UseRetry (Polly RetryPolicy)
		  └─ UseTimeout (Polly TimeoutPolicy)
			  └─ FakeChatClient (provider)
```

**Pipeline**: CircuitBreaker (outermost) → Retry → Timeout → Provider (innermost)

The circuit breaker wraps the retry layer. When the overall failure ratio exceeds a threshold, the breaker **opens** and immediately returns 503 Service Unavailable without calling the provider.

## Running the Demo

### Setup
```bash
cd ResiliencyTimeoutRetryCircuitBreaker
dotnet run
```

The API starts listening on `https://localhost:49282`.

### Running the Stress Test
In a separate terminal:
```bash
cd ResiliencyTimeoutRetryCircuitBreaker
./stress.ps1
```

## Scenario Matrix

The fake provider can simulate three transient failure modes. Switch between them to see how the circuit breaker protects against sustained failures:

### 1. CyclicServerError (Default)
**Configuration**: `appsettings.json`

Simulates **cyclic 500 errors** with a predictable pattern: fails on calls 1, 2, 3; succeeds on call 4; repeats.

**Run**:
```bash
dotnet run
```

**Behavior**:
- ~75% failure rate (3 out of every 4 calls fail)
- Circuit breaker settings:
  - FailureRatio: 50%
  - SamplingDuration: 10 seconds
  - MinimumThroughput: 3 calls to sample
  - BreakDuration: 5 seconds (half-open after timeout)
- **Result**: After 3+ calls sampled with >50% failures → breaker opens → 503 instantly
- After 5 seconds in OPEN state → transitions to HALF-OPEN and allows one probe
- If probe succeeds → breaker closes again

**What You'll See**:
```
--- Request 1 of 8 ---
200 OK  answer: Fake answer (call 4 succeeded, retry helped)

--- Request 2 of 8 ---
502  title: The request failed - all retries exhausted.

--- Request 3 of 8 ---
502  title: The request failed - all retries exhausted.

--- Request 4 of 8 ---
503  title: Service unavailable (circuit is open).

--- Request 5 of 8 ---
503  title: Service unavailable (circuit is open).
```

**App Logs**:
```
[CIRCUIT] Ratio exceeded. Calls sampled: 3, Failure ratio: 100%. Opening circuit.
[CIRCUIT] Circuit state changed: Closed -> Open
[CIRCUIT] Circuit is open. Rejecting request without calling provider.
```

**Lesson**: Once a provider is consistently failing (>50% in last 10s), failing fast (503) is better than wasting retries on a broken backend.

---

### 2. RequestTimeout
**Configuration**: `appsettings.RequestTimeout.json`

Simulates **deterministic server-side timeout**: FakeChatClient returns HTTP 408 on every call.

**Run**:
```bash
$env:FakeChatClient__Scenario="RequestTimeout"
dotnet run
```

**Behavior**:
- 100% failure rate (408 on every call)
- 408 is transient, so retry tries all 3 attempts per logical request
- After 3 failed calls with 100% failure ratio → breaker opens immediately
- Subsequent requests get 503 Service Unavailable without retry

**What You'll See**:
```
--- Request 1 of 8 ---
502  title: The request failed - all retries exhausted.

--- Request 2 of 8 ---
502  title: The request failed - all retries exhausted.

--- Request 3 of 8 ---
502  title: The request failed - all retries exhausted.

--- Request 4 of 8 ---
503  title: Service unavailable (circuit is open).

--- Request 5 of 8 ---
503  title: Service unavailable (circuit is open).
```

**App Logs**:
```
[RETRY] Attempt #1 scheduled. Delay: 300ms. Reason: 408 Request Timeout
[RETRY] Attempt #2 scheduled. Delay: 600ms. Reason: 408 Request Timeout
[CIRCUIT] Ratio exceeded. Calls sampled: 3, Failure ratio: 100%. Opening circuit.
[CIRCUIT] Circuit is open. Rejecting request without calling provider.
```

**Lesson**: A service that consistently returns 408 is unhealthy. The circuit breaker detects this and protects your system from waste.

---

### 3. NoResponse
**Configuration**: `appsettings.NoResponse.json`

Simulates **persistent network failure**: FakeChatClient returns status 0 on every call.

**Run**:
```bash
$env:FakeChatClient__Scenario="NoResponse"
dotnet run
```

**Behavior**:
- 100% failure rate (status 0 on every call)
- Status 0 is transient, so retry tries all 3 attempts
- After 3 failed calls with 100% failure ratio → breaker opens immediately
- Subsequent requests get 503 Service Unavailable

**What You'll See**:
```
--- Request 1 of 8 ---
502  title: The request failed - all retries exhausted.

--- Request 2 of 8 ---
502  title: The request failed - all retries exhausted.

--- Request 3 of 8 ---
503  title: Service unavailable (circuit is open).

--- Request 4 of 8 ---
503  title: Service unavailable (circuit is open).
```

**App Logs**:
```
[RETRY] Attempt #1 scheduled. Delay: 300ms. Reason: Network failure (status 0)
[RETRY] Attempt #2 scheduled. Delay: 600ms. Reason: Network failure (status 0)
[CIRCUIT] Ratio exceeded. Calls sampled: 3, Failure ratio: 100%. Opening circuit.
[CIRCUIT] Circuit is open. Rejecting request without calling provider.
```

**Lesson**: When the network is down, retries won't help. The circuit breaker fails fast and stops wasting latency on doomed attempts.

---

## Key Insights

1. **Circuit Breaker Protects Your System**: Stops wasting resources once a provider is broken.
2. **Ratio-Based vs. Count-Based**: This circuit uses a **ratio threshold** (Polly's default)—it opens when failures exceed 50% in the sampling window.
3. **Half-Open Probes**: After BreakDuration (5s), the circuit tries one probe. If it succeeds, the circuit closes; if it fails again, it stays open.
4. **Transient Detection**: The circuit breaker counts 500, 408, and status 0 as failures equally. All are considered transient, but all trigger the breaker.

---

## Observing Metrics

After running the stress test, check the `/stats` endpoint:

```bash
curl -sk https://localhost:49282/stats | jq .
```

**Key fields**:
- `totalCalls` — Provider calls actually made (once breaker opens, this stops growing)
- `successfulCalls` — Requests that succeeded
- `circuitBreakerRejections` — Requests rejected by open circuit
- `inFlight` — Currently processing calls

---

## Comparison with Previous Modules

| Module | Strategy | When to Use |
|--------|----------|------------|
| **Module 1** | Timeout | Bound worst-case latency |
| **Module 2** | Retry + Timeout | Recover from transient blips |
| **Module 3** (this) | Circuit Breaker + Retry + Timeout | Protect against sustained unhealthiness |

---

## Course Context

- **Module**: 1 – Operational foundations and resilient AI endpoints
- **Clip**: 2 – Retry, timeout, and circuit breaker
- **Focus**: Adding circuit breaker to prevent retry amplification into resource exhaustion; understanding failure patterns and handoff to fallback strategy (Module 3)
