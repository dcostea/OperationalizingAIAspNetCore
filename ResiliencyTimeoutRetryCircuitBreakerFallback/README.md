# ResiliencyTimeoutRetryCircuitBreakerFallback

## Overview

Demonstrates **graceful degradation**: fallback + circuit breaker + retry + timeout using Polly inside MEAI chat-client middleware.

- **Pattern**: Fallback → Circuit Breaker → Retry → Timeout
- **Scenario**: Tests how to keep serving users even when the primary AI provider fails
- **Learning**: Fallback ensures the caller always gets a [200 OK] response, trading answer quality for availability

## Architecture

```
IChatClient
  └─ UseFallback (Polly FallbackPolicy with cascading tiers)
	└─ UseCircuitBreaker (Polly CircuitBreakerPolicy)
	  └─ UseRetry (Polly RetryPolicy)
		└─ UseTimeout (Polly TimeoutPolicy)
		  └─ Primary FakeChatClient

  On fallback:
	Tier 1: Cached last-known-good response (same model, potentially stale)
	Tier 2: Secondary FakeChatClient (downgraded model, real-time)
	Tier 3: Static degraded message (minimal guarantee, never crashes)
```

**Pipeline**: Fallback (outermost) → CircuitBreaker → Retry → Timeout → Primary Provider → Secondary Provider

The fallback policy **catches all exceptions** from the primary pipeline and:
1. **Tier 1**: Returns a cached successful response (if available)
2. **Tier 2**: Calls a secondary (downgraded) AI model via a separate chat client
3. **Tier 3**: Returns a static degraded-service message

Result: **The caller always receives [200 OK]**, with varying answer quality.

## Running the Demo

### Setup
```bash
cd ResiliencyTimeoutRetryCircuitBreakerFallback
dotnet run
```

The API starts listening on `https://localhost:49378`.

### Running the Stress Test
In a separate terminal:
```bash
cd ResiliencyTimeoutRetryCircuitBreakerFallback
./stress.ps1
```

## Scenario Matrix

The fake provider can simulate three transient failure scenarios. Switch between them to see how graceful degradation handles sustained primary failures:

### 1. CyclicServerError + RandomServerError (Default)
**Configuration**: `appsettings.json`

**Primary**: Fails on calls 1, 2, 3; succeeds on call 4 (pattern: `providerCallNumber % 4 != 0`)
**Secondary**: Succeeds with 50% probability (100% with default `Scenario=None`)

**Run**:
```bash
dotnet run
```

**Behavior**:
- Primary circuit breaker opens when >50% of calls fail in last 10s with ≥3 samples
- Once open, fallback activates:
  - Tier 1: Logs a cache hit and returns the cached response (if available from previous success)
  - Tier 2: Calls secondary provider (succeeds ~50% probability)
  - Tier 3: Returns static degraded message if secondary also fails
- **Result**: ALL requests return [200 OK] (no 500, 502, or 503 errors)

**What You'll See**:
```
--- Request 1 of 8 ---
[200 OK]  answer: Hello, what is the weather today?

--- Request 2 of 8 ---
[200 OK]  answer: [FALLBACK: TIER 2] Secondary provider response. [DOWNGRADED MODEL] 'Hello, what is the weather today?'

--- Request 3 of 8 ---
[200 OK]  answer: [FALLBACK: TIER 3] Static degraded response. The AI service is temporarily unavailable. Please try again later.

--- Request 4 of 8 ---
[200 OK]  answer: [FALLBACK: TIER 1] Cached response (2.4 s old). Hello, what is the weather today?
```

**App Logs**:
```
[RETRY] [500 Internal Server Error] Scheduling retry #1 in 300 ms — Error while processing cyclic request.
[CIRCUIT OPEN] Failure threshold exceeded — retry in 5 s.
[FALLBACK DEGRADATION] Circuit open: provider calls are paused. Retry later.
[FALLBACK: TIER 1] Cache miss — trying secondary provider.
[FALLBACK: TIER 2] Secondary provider response.
```

**Stats** (from `/stats` endpoint):
- `primary.totalCalls` — Calls made to primary before the circuit opens
- `secondary.successfulCalls` — Secondary-provider calls that succeeded

**Lesson**: Fallback tiers provide a graceful degradation path. Users get _something_, even when the primary fails.

---

### ServiceUnavailable (Primary Returns HTTP 503)

**Primary**: Returns the sample's HTTP 503 provider-unavailable response on every call
**Secondary**: Succeeds with 50% probability

**Run**:
```bash
$env:FakeChatClientOptions__Scenario="ServiceUnavailable"
dotnet run
```

**Behavior**:
- 100% failure rate from primary (the sample treats 503 as transient, so all 3 retry attempts run)
- After 3 failed calls → primary circuit opens immediately
- All subsequent requests trigger fallback without retry waste
- Fallback cascade activates

**What You'll See**:
```
--- Request 1 of 8 ---
[200 OK]  answer: [FALLBACK: TIER 2] Secondary provider response. [DOWNGRADED MODEL] 'Hello, what is the weather today?' [secondary succeeded]

--- Request 2 of 8 ---
[200 OK]  answer: [FALLBACK: TIER 3] Static degraded response. The AI service is temporarily unavailable. Please try again later. [secondary failed]

--- Request 3 of 8 ---
[200 OK]  answer: [FALLBACK: TIER 1] Cached response (1.2 s old). Hello, what is the weather today? [cache hit]

--- Request 4 of 8 ---
[200 OK]  answer: [FALLBACK: TIER 2] Secondary provider response. [DOWNGRADED MODEL] 'Hello, what is the weather today?' [secondary succeeded]
```

**Lesson**: Persistent provider unavailability opens the circuit. Once open, fallback handles local circuit rejections without calling the primary again.

---

## Key Insights

1. **Fallback Ensures Availability**: By trading answer quality for uptime, fallback keeps your service running even when the primary fails.
2. **Cascading Tiers**: Tier 1 (cache) is fastest; Tier 2 (secondary) adds latency but is still real-time; Tier 3 (static) is a last resort.
3. **THE CALLER ALWAYS GETS 200**: No 500, 502, or 503. The user might see degraded output, but the service never crashes.
4. **Circuit Breaker Enables Fallback**: Once the circuit opens, fallback doesn't waste retries trying the broken primary.

---

## Observing Metrics

After running the stress test, check the `/stats` endpoint:

```bash
curl -sk https://localhost:49378/stats | jq .
```

**Look for**:
- `secondary.successfulCalls` — Secondary-provider calls that succeeded
- `primary.failedCalls` and `secondary.failedCalls` — Failed calls for each fake provider

**Example**:
```json
{
  "primary": {
	"totalCalls": 8,
	"successfulCalls": 1,
	"failedCalls": 7
  },
  "secondary": {
	"totalCalls": 3,
	"successfulCalls": 2,
	"failedCalls": 1
  }
}
```

Interpretation:
- Primary made 8 calls (3 retries per logical request for first request, then circuit opened)
- Primary succeeded once (call 4 in the pattern)
- Circuit rejected 4 requests (logic stayed in the Closed→Open window)
- Secondary was tried 3 times, succeeded 2 times

---

## Course Context

- **Module**: 1 – Operational foundations and resilient AI endpoints
- **Clip**: 2 & 3 – Full resilience pipeline with graceful degradation
- **Focus**: The ultimate goal: keeping your service available even when dependencies fail. Graceful degradation is the customer-facing strategy that combines timeout, retry, and circuit breaker.

---

## Real-World Application

In production:
- **Primary**: Your main (e.g., expensive) AI model endpoint
- **Secondary**: A cheaper or faster fallback model, or a cached/template-based response
- **Tier 3**: A helpful, honest message: "Service is temporarily degraded. Try again in a moment."

Example:
```
Primary: GPT-4 (fast, accurate, expensive)
Secondary: GPT-3.5 or Llama (cheaper, slightly slower, good enough)
Tier 3: "I'm experiencing high load. Here's a sample response: ..."
