# ResiliencyTimeout

## Overview

Demonstrates a **single resilience strategy: client-side timeout** using Polly inside MEAI chat-client middleware.

- **Pattern**: Timeout (per-attempt)
- **Scenario**: Tests how to bound long-running AI provider calls
- **Learning**: A timeout is your first circuit breaker—it fails fast on slow responses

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

Simulates **client-side latency**: FakeChatClient responds with a [504 Gateway Timeout] due to exceeding the 2-second timeout window.

**Run**:
```bash
dotnet run
```

**Behavior**:
- Every request exceeds the 2s timeout → [504 Gateway Timeout]

**What You'll See**:
```
--- Request 1 of 5 ---
504  title: The request timed out waiting for the AI provider.

--- Request 2 of 5 ---
504  title: The request timed out waiting for the AI provider.

--- Request 3 of 5 ---
504  title: The request timed out waiting for the AI provider.
```

**Lesson**: Timeout bounds how long to wait for an answer. When the client doesn't hear back within the window, it gives up.

---

### 2. ServiceUnavailable
**Configuration override**: environment variable

Simulates **network failure**: FakeChatClient returns status 0 (no HTTP response) on every call, representing dropped connections or DNS failures.

**Run**:
```bash
$env:FakeChatClientOptions__Scenario="ServiceUnavailable"
dotnet run
```

**Behavior**:
- Every call fails with status 0 (transient, per `IsTransient()` method)
- Timeout layer handles it as a transient network failure
- Result: [504 Gateway Timeout]

**What You'll See**:
```
--- Request 1 of 5 ---
504  title: The request timed out waiting for the AI provider.

--- Request 2 of 5 ---
504  title: The request timed out waiting for the AI provider.

--- Request 3 of 5 ---
504  title: The request timed out waiting for the AI provider.
```

**Lesson**: Timeout is your first circuit breaker for network failures. When the connection never establishes, timeout catches it.

---

### 3. None (Successful Requests)
**Configuration**: N/A

By default, without any faulty simulation, the client should receive timely responses.

**Expected Behavior**:
- All requests complete successfully within the timeout window → [200 OK]

**What You'll See**:

```
--- Request 1 of 5 ---
[200 OK]  answer: [Primary provider] 'Hello, what is the weather today?' [Provider call 1 succeeded]

--- Request 2 of 5 ---
[200 OK]  answer: [Primary provider] 'Hello, what is the weather today?' [Provider call 2 succeeded]

--- Request 3 of 5 ---
[200 OK]  answer: [Primary provider] 'Hello, what is the weather today?' [Provider call 3 succeeded]
```

**Lesson**: When the provider is healthy and responds in a timely manner, requests succeed as expected.

---

## Key Insights

1. **Timeout is Defensive**: Even if the provider is healthy, a timeout bounds worst-case latency.
2. **Latency vs. API failure**: `SlowResponse` exercises the caller's timeout, while `ServiceUnavailable` is a documented transient OpenAI HTTP 503 response.
3. **Single Strategy Limitation**: A timeout alone can't distinguish between temporary glitches and systemic failures. Module 2 (Retry) and Module 3 (Circuit Breaker) add sophistication.

---

## Observing Metrics

After running the stress test, check the `/stats` endpoint to see provider counters:

```bash
curl -sk https://localhost:49278/stats | jq .
```

**Key fields**:
- `totalProviderCalls` — Number of calls made to the provider
- `successfulProviderCalls` — Calls that returned 200 within the timeout window
- `failedProviderCalls` — Calls that failed, including those that timed out

Timed-out provider calls count as failed. Monitor these metrics to gauge the impact of the timeout strategy.

---

## Course Context

- **Module**: 1 – Operational foundations and resilient AI endpoints
- **Clip**: 2 – Retry, timeout, and circuit breaker
- **Focus**: Understanding why a naive timeout-only strategy is insufficient
