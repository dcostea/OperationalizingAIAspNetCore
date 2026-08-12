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

The circuit breaker wraps the retry layer. When the overall failure ratio exceeds a threshold, the breaker **opens** and immediately returns [503 Service Unavailable] without calling the provider.

The 2-second attempt timeout, 300/600 ms retry delays, 10-second sampling window, minimum throughput of 3, and 5-second break duration are teaching values chosen to make each transition observable quickly. Production values should be derived from measured latency, traffic, quotas, and provider recovery behavior.

The breaker pipeline is built once when the `IChatClient` is registered and is shared across requests. Its closed/open/half-open history lives in that shared instance; rebuilding the pipeline per request would reset the history and prevent the breaker from protecting the API.

## Running the Demo

### Setup
```bash
cd ResiliencyTimeoutRetryCircuitBreaker
dotnet run
```

The API starts listening on `https://localhost:49276`.

### Running the Stress Test
In a separate terminal:
```bash
cd ResiliencyTimeoutRetryCircuitBreaker
./stress.ps1
```

## Scenario Matrix

The fake provider can simulate five transient failure modes. Switch between them to see how the circuit breaker protects against sustained failures:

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
	- MinimumThroughput: 3 logical request outcomes to sample
  - BreakDuration: 5 seconds (half-open after timeout)
- **Result**: After 3+ logical requests finish within the sampling window with >50% failures → breaker opens → 503 instantly
- After 5 seconds in OPEN state → transitions to HALF-OPEN and allows one probe
- If probe succeeds → breaker closes again

**What You'll See**:
```
--- Request 1 of 8 ---
[200 OK]  answer: Hello, what is the weather today?

--- Request 2 of 8 ---
500  title: The AI provider returned an error.

--- Request 3 of 8 ---
500  title: The AI provider returned an error.

--- Request 4 of 8 ---
503  title: The local circuit breaker rejected the request without calling the AI provider.

--- Request 5 of 8 ---
503  title: The local circuit breaker rejected the request without calling the AI provider.
```

**App Logs**:
```
[RETRY] [500 Internal Server Error] Scheduling retry #1 in 300 ms — Error while processing cyclic request.
[CIRCUIT OPEN] Failure threshold exceeded — retry in 5 s.
[CIRCUIT OPEN] [503 Service Unavailable] Circuit open: provider calls are paused. Retry later.
```

**Lesson**: Once a provider is consistently failing (>50% in last 10s), failing fast (503) is better than wasting retries on a broken backend.

---

### 2. RandomServerError
**Configuration override**: environment variable

Simulates **random 500 errors**: FakeChatClient returns HTTP 500 with 50% probability, 200 otherwise.

**Run**:
```bash
$env:FakeChatClientOptions__Scenario="RandomServerError"
$env:FakeChatClientOptions__Randomness="0.5"
dotnet run
```

**Behavior**:
- Varies: ~0-50% failure rate depending on randomness
- Circuit breaker opens if failures exceed 50% in sampling window
- Expected failed call pattern: 1-2-3, 1-2, or 1 (depending on randomness)
- Subsequent requests get [503 Service Unavailable] if circuit is open

**What You'll See**:
```
--- Request 1 of 8 ---
[200 OK]  answer: Hello, what is the weather today?

--- Request 2 of 8 ---
500  title: The AI provider returned an error.

--- Request 3 of 8 ---
503  title: The local circuit breaker rejected the request without calling the AI provider.

--- Request 4 of 8 ---
503  title: The local circuit breaker rejected the request without calling the AI provider.
```

**App Logs**:
```
[RETRY] [500 Internal Server Error] Scheduling retry #1 in 300 ms — Error while processing random request.
[CIRCUIT OPEN] Failure threshold exceeded — retry in 5 s.
[CIRCUIT OPEN] [503 Service Unavailable] Circuit open: provider calls are paused. Retry later.
```

**Lesson**: The circuit breaker quickly opens on sustained random failures, protecting the system from slow recovery patterns.

---

### 3. SlowResponse
**Configuration override**: environment variable

Simulates **slow server response**: FakeChatClient exceeds the per-attempt timeout on every call.

**Run**:
```bash
$env:FakeChatClientOptions__Scenario="SlowResponse"
dotnet run
```

**Behavior**:
- 100% failure rate: every attempt exceeds the 2s per-attempt timeout, so `TimeoutRejectedException` counts toward the circuit breaker's failure ratio
- After 3+ logical requests finish as timeouts within the sampling window, the breaker opens
- Subsequent requests get [503 Service Unavailable] without calling the provider

**What You'll See**:
```
--- Request 1 of 8 ---
504  title: The local timeout strategy stopped all configured provider attempts.

--- Request 2 of 8 ---
504  title: The local timeout strategy stopped all configured provider attempts.

--- Request 3 of 8 ---
503  title: The local circuit breaker rejected the request without calling the AI provider.

--- Request 4 of 8 ---
503  title: The local circuit breaker rejected the request without calling the AI provider.
```

**App Logs**:
```
[TIMEOUT] [504 Gateway Timeout] Provider attempt timed out after 2 s.
[RETRY] [504 Gateway Timeout] Scheduling retry #1 in 300 ms — Provider attempt timed out after 2 s.
[CIRCUIT OPEN] Failure threshold exceeded — retry in 5 s.
[CIRCUIT OPEN] [503 Service Unavailable] Circuit open: provider calls are paused. Retry later.
```

**Lesson**: The circuit breaker also protects against calls that are consistently too slow, not just outright errors.

---

### 4. ServiceUnavailable
**Configuration override**: environment variable

Simulates persistent provider unavailability: FakeChatClient returns HTTP 503 on every call.

**Run**:
```bash
$env:FakeChatClientOptions__Scenario="ServiceUnavailable"
dotnet run
```

**Behavior**:
- 100% failure rate (HTTP 503 on every provider call)
- The sample classifier treats 503 as transient, so retry tries all 3 attempts
- After 3 failed logical requests with 100% failure ratio → breaker opens
- Subsequent requests get [503 Service Unavailable]

**What You'll See**:
```
--- Request 1 of 8 ---
503  title: The AI provider returned an error.

--- Request 2 of 8 ---
503  title: The AI provider returned an error.

--- Request 3 of 8 ---
503  title: The local circuit breaker rejected the request without calling the AI provider.

--- Request 4 of 8 ---
503  title: The local circuit breaker rejected the request without calling the AI provider.
```

**App Logs**:
```
[RETRY] [503 Service Unavailable] Scheduling retry #1 in 300 ms — The engine is currently overloaded. Please try again later.
[RETRY] [503 Service Unavailable] Scheduling retry #2 in 600 ms — The engine is currently overloaded. Please try again later.
[CIRCUIT OPEN] Failure threshold exceeded — retry in 5 s.
[CIRCUIT OPEN] [503 Service Unavailable] Circuit open: provider calls are paused. Retry later.
```

**Lesson**: Persistent provider unavailability eventually opens the circuit. Local circuit rejections then fail fast without calling the provider.

---

### 5. None
**Configuration override**: environment variable

Simulates **healthy provider**: FakeChatClient always succeeds immediately with HTTP 200.

**Run**:
```bash
$env:FakeChatClientOptions__Scenario="None"
dotnet run
```

**Behavior**:
- 100% success rate (HTTP 200)
- Circuit breaker remains closed

**What You'll See**:
```
--- Request 1 of 8 ---
[200 OK]  answer: Hello, what is the weather today?

--- Request 2 of 8 ---
[200 OK]  answer: Hello, what is the weather today?

--- Request 3 of 8 ---
[200 OK]  answer: Hello, what is the weather today?

--- Request 4 of 8 ---
[200 OK]  answer: Hello, what is the weather today?
```

**App Logs**: No `[RETRY]`, `[TIMEOUT]`, or `[CIRCUIT ...]` warnings — every request succeeds on the first provider call.

**Lesson**: In a healthy state, the circuit remains closed, and all requests succeed.

---

## Key Insights

1. **Circuit Breaker Protects Your System**: Stops wasting resources once a provider is broken.
2. **Ratio-Based vs. Count-Based**: This circuit uses a **ratio threshold** (Polly's default)—it opens when failures exceed 50% in the sampling window.
3. **Half-Open Probes**: After BreakDuration (5s), the circuit tries one probe. If it succeeds, the circuit closes; if it fails again, it stays open.
4. **Transient Detection**: The sample circuit breaker counts temporary 429, 500, and 503 provider responses, while excluding 429 with `error.code=insufficient_quota`.

---

## Observing Metrics

After running the stress test, check the `/stats` endpoint:

```bash
curl -sk https://localhost:49276/stats | jq .
```

**Key fields**:
- `totalCalls` — Fake-provider calls actually made (once the breaker opens, this stops growing)
- `successfulCalls` — Provider calls that succeeded
- `failedCalls` — Provider calls that failed

---

## Comparison with Previous Samples

| Sample | Strategy | When to Use |
|--------|----------|------------|
| `ResiliencyTimeout` | Timeout | Bound worst-case latency |
| `ResiliencyTimeoutRetry` | Retry + Timeout | Recover from transient blips |
| `ResiliencyTimeoutRetryCircuitBreaker` (this) | Circuit Breaker + Retry + Timeout | Protect against sustained unhealthiness |

---

## Course Context

- **Module**: 1 – Operational foundations and resilient AI endpoints
- **Clip**: 2 – Retry, timeout, and circuit breaker
- **Focus**: Adding circuit breaker to prevent retry amplification into resource exhaustion; understanding failure patterns and handoff to the graceful-degradation fallback strategy demonstrated in `ResiliencyTimeoutRetryCircuitBreakerFallback`
