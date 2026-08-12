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
	- A request returns the final provider 500 only if all 3 attempts fail (probability ~12.5%)
- Exponential backoff: first retry delay 300ms, second 600ms

**What You'll See**:
```
--- Request 1 of 4 ---
[200 OK]  answer: Hello, what is the weather today?

--- Request 2 of 4 ---
[200 OK]  answer: Hello, what is the weather today?

--- Request 3 of 4 ---
500  title: The AI provider returned an error response.
```

**App Logs**:
```
[RETRY] [500 Internal Server Error] Scheduling retry #1 in 300 ms — Error while processing random request.
[RETRY] [500 Internal Server Error] Scheduling retry #2 in 600 ms — Error while processing random request.
[PRIMARY RETRIES EXHAUSTED] [500 Internal Server Error] Error while processing random request.
```

**Lesson**: Retry amplifies success probability. Even with 50% per-attempt failure, 3 attempts give ~87.5% success.

---

### 2. SlowResponse
**Configuration override**: environment variable

Simulates a slow provider call that causes the **local timeout strategy** to stop every attempt.

**Run**:
```bash
$env:FakeChatClientOptions__Scenario="SlowResponse"
dotnet run
```

**Behavior**:
- 100% failure rate (every call times out)
- Timeout per attempt is 2s (2000ms). Three attempts plus the configured 300ms and 600ms retry delays take roughly 6.9s plus scheduling overhead.
- This is a per-attempt timeout; the sample does not add a separate overall request deadline beyond caller cancellation.
- All 3 attempts time out → the sample API returns [504 Gateway Timeout]

**What You'll See**:
```
--- Request 1 of 4 ---
504  title: The local timeout strategy stopped every provider attempt, exhausting all retries.

--- Request 2 of 4 ---
504  title: The local timeout strategy stopped every provider attempt, exhausting all retries.

--- Request 3 of 4 ---
504  title: The local timeout strategy stopped every provider attempt, exhausting all retries.
```

**App Logs**:
```
[TIMEOUT] [504 Gateway Timeout] Provider attempt timed out after 2 s.
[RETRY] [504 Gateway Timeout] Scheduling retry #1 in 300 ms — Provider attempt timed out after 2 s.
[TIMEOUT] [504 Gateway Timeout] Provider attempt timed out after 2 s.
[RETRY] [504 Gateway Timeout] Scheduling retry #2 in 600 ms — Provider attempt timed out after 2 s.
[TIMEOUT] [504 Gateway Timeout] Provider attempt timed out after 2 s.
[PRIMARY RETRIES EXHAUSTED] [504 Gateway Timeout] Provider attempt timed out after 2 s.
```

**Lesson**: Server took too long to respond. Retry won't help if the server is persistently slow—you need the circuit breaker added in `ResiliencyTimeoutRetryCircuitBreaker`.

---

### 3. ServiceUnavailable
**Configuration override**: environment variable

Simulates the focused fake-provider **HTTP 503** unavailable response on every call.

**Run**:
```bash
$env:FakeChatClientOptions__Scenario="ServiceUnavailable"
dotnet run
```

**Behavior**:
- 100% failure rate (every provider call returns HTTP 503)
- The classifier treats the sample's 503 as transient, so retry engages
- All 3 attempts fail → the sample API preserves the final provider HTTP 503

**What You'll See**:
```
--- Request 1 of 4 ---
503  title: The AI provider returned an error response.

--- Request 2 of 4 ---
503  title: The AI provider returned an error response.
```

**App Logs**:
```
[RETRY] [503 Service Unavailable] Scheduling retry #1 in 300 ms — The engine is currently overloaded. Please try again later.
[RETRY] [503 Service Unavailable] Scheduling retry #2 in 600 ms — The engine is currently overloaded. Please try again later.
[PRIMARY RETRIES EXHAUSTED] [503 Service Unavailable] The engine is currently overloaded. Please try again later.
```

**Lesson**: This sample treats its focused provider-unavailable 503 as transient. Retry is bounded; persistent unavailability needs circuit breaker and fallback.

---

## Key Insights

1. **Retry Amplifies Success**: For the sample's transient provider responses (429 rate limit, 500, and 503), bounded retry can increase reliability.
2. **Exponential Backoff**: Delays grow (300ms, 600ms) to avoid thundering herd and give the provider time to recover.
3. **Timeout + Retry**: Each attempt is bounded by a timeout. If one attempt takes >2s, the next one is retried.
4. **Classification Is Explicit**: The sample classifier handles temporary 429, 500, and 503 responses, while excluding 429 with `error.code=insufficient_quota`.

---

## Observing Metrics

After running the stress test, check the `/stats` endpoint:

```bash
curl -sk https://localhost:49280/stats | jq .
```

**Key fields**:
- `totalCalls` — Total fake-provider attempts across all logical requests
- `successfulCalls` — Provider attempts that succeeded
- `failedCalls` — Provider attempts that failed

**Example**:
- 4 logical requests (stress.ps1 sends 4)
- 8 total provider calls (some requests retried)
- 3 successful logical requests, 1 exhausted

---

## Course Context

- **Module**: 1 – Operational foundations and resilient AI endpoints
- **Clip**: 2 – Retry, timeout, and circuit breaker
- **Focus**: Building on timeout with retry strategy; understanding exponential backoff and transient fault handling
