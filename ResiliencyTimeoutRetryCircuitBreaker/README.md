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
  - MinimumThroughput: 3 calls to sample
  - BreakDuration: 5 seconds (half-open after timeout)
- **Result**: After 3+ calls sampled with >50% failures → breaker opens → 503 instantly
- After 5 seconds in OPEN state → transitions to HALF-OPEN and allows one probe
- If probe succeeds → breaker closes again

**What You'll See**:
```
--- Request 1 of 8 ---
[200 OK]  answer: Fake answer (call 4 succeeded, retry helped)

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

### 2. RandomServerError
**Configuration**: `appsettings.RandomServerError.json`

Simulates **random 500 errors**: FakeChatClient returns HTTP 500 with 50% probability, 200 otherwise.

**Run**:
```bash
$env:FakeChatClientOptions__Scenario="RandomServerError"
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
[200 OK]  answer: Fake answer (call succeeded, retry helped)

--- Request 2 of 8 ---
502  title: The request failed - all retries exhausted.

--- Request 3 of 8 ---
503  title: Service unavailable (circuit is open).

--- Request 4 of 8 ---
503  title: Service unavailable (circuit is open).
```

**App Logs**:
```
[CIRCUIT] Ratio exceeded. Calls sampled: 3, Failure ratio: 67%. Opening circuit.
[CIRCUIT] Circuit is open. Rejecting request without calling provider.
```

**Lesson**: The circuit breaker quickly opens on sustained random failures, protecting the system from slow recovery patterns.

---

### 3. SlowResponse
**Configuration**: `appsettings.SlowResponse.json`

Simulates **slow server response**: FakeChatClient takes 2 seconds and then returns HTTP 200.

**Run**:
```bash
$env:FakeChatClientOptions__Scenario="SlowResponse"
dotnet run
```

**Behavior**:
- 100% success rate (HTTP 200), but with high latency (2 seconds)
- After one slow response, the breaker opens if delay exceeds timeout
- Subsequent requests get [503 Service Unavailable] if circuit is open

**What You'll See**:
```
--- Request 1 of 8 ---
[200 OK]  answer: Fake answer (call succeeded)

--- Request 2 of 8 ---
[200 OK]  answer: Fake answer (call succeeded)

--- Request 3 of 8 ---
503  title: Service unavailable (circuit is open).

--- Request 4 of 8 ---
503  title: Service unavailable (circuit is open).
```

**App Logs**:
```
[Timeout] Request timed out.
[CIRCUIT] Circuit is open. Rejecting request without calling provider.
```

**Lesson**: The circuit breaker also protects against slow but successful responses that can exhaust resources.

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
- After 3 failed calls with 100% failure ratio → breaker opens immediately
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
[RETRY] [503 Service Unavailable] Scheduling retry #1 in 300 ms — ...
[RETRY] [503 Service Unavailable] Scheduling retry #2 in 600 ms — ...
[CIRCUIT] Ratio exceeded. Calls sampled: 3, Failure ratio: 100%. Opening circuit.
[CIRCUIT] Circuit is open. Rejecting request without calling provider.
```

**Lesson**: Persistent provider unavailability eventually opens the circuit. Local circuit rejections then fail fast without calling the provider.

---

### 5. None
**Configuration**: `appsettings.None.json`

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
[200 OK]  answer: Fake answer (call succeeded)

--- Request 2 of 8 ---
[200 OK]  answer: Fake answer (call succeeded)

--- Request 3 of 8 ---
[200 OK]  answer: Fake answer (call succeeded).

--- Request 4 of 8 ---
[200 OK]  answer: Fake answer (call succeeded).
```

**App Logs**:
```
[CIRCUIT] Circuit state changed: Open -> Closed
```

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
