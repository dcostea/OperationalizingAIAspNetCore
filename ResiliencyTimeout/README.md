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

The fake provider can simulate three transient failure modes. Switch between them to see how the timeout strategy handles different types of failures:

### 1. SlowResponse (Default)
**Configuration**: `appsettings.json`

Simulates **client-side latency**: FakeChatClient randomly sends slow responses that exceed the timeout window.

**Run**:
```bash
dotnet run
```

**Behavior**:
- ~50% of requests exceed the 2s timeout → 504 Gateway Timeout
- ~50% of requests complete within timeout → 200 OK
- Mix of successes and failures on each run

**What You'll See**:
```
--- Request 1 of 5 ---
200 OK  answer: Fake answer to: 'Hello, what is the weather today?'. Request 1 was accepted.

--- Request 2 of 5 ---
504  title: The request timed out waiting for the AI provider.

--- Request 3 of 5 ---
200 OK  answer: Fake answer to: 'Hello, what is the weather today?'. Request 3 was accepted.
```

**Lesson**: Timeout bounds how long to wait for an answer. When the client doesn't hear back within the window, it gives up.

---

### 2. RequestTimeout
**Configuration**: `appsettings.RequestTimeout.json`

Simulates **server-side timeout response**: FakeChatClient responds with HTTP 408 (Request Timeout) on every call.

**Run**:
```bash
$env:FakeChatClient__Scenario="RequestTimeout"
dotnet run
```

**Behavior**:
- Every call returns 408 (transient, per `IsTransient()` method)
- Timeout layer treats it as a transient fault
- Result: 504 Gateway Timeout (timeout strategy doesn't distinguish 408 from other transients)

**What You'll See**:
```
--- Request 1 of 5 ---
504  title: The request timed out waiting for the AI provider.

--- Request 2 of 5 ---
504  title: The request timed out waiting for the AI provider.

--- Request 3 of 5 ---
504  title: The request timed out waiting for the AI provider.
```

**Lesson**: Distinguish server saying "I timed out" (408) from client timeout (slow latency). Both are transient, but they're different failure modes.

---

### 3. NoResponse
**Configuration**: `appsettings.NoResponse.json`

Simulates **network failure**: FakeChatClient returns status 0 (no HTTP response) on every call, representing dropped connections or DNS failures.

**Run**:
```bash
$env:FakeChatClient__Scenario="NoResponse"
dotnet run
```

**Behavior**:
- Every call fails with status 0 (transient, per `IsTransient()` method)
- Timeout layer handles it as a transient network failure
- Result: 504 Gateway Timeout

**What You'll See**:
```
--- Request 1 of 5 ---
504  title: The request timed out waiting for the AI provider.

--- Request 2 of 5 ---
504  title: The request timed out waiting for the AI provider.
```

**Lesson**: Timeout is your first circuit breaker for network failures. When the connection never establishes, timeout catches it.

---

## Key Insights

1. **Timeout is Defensive**: Even if the provider is healthy, a timeout bounds worst-case latency.
2. **Transient vs. Deterministic**: All three scenarios (SlowResponse 50%, RequestTimeout 100%, NoResponse 100%) are transient per `IsTransient()`, but they have different characteristics.
3. **Single Strategy Limitation**: A timeout alone can't distinguish between temporary glitches and systemic failures. Module 2 (Retry) and Module 3 (Circuit Breaker) add sophistication.

---

## Observing Metrics

After running the stress test, check the `/stats` endpoint to see provider counters:

```bash
curl -sk https://localhost:49278/stats | jq .
```

**Key fields**:
- `totalCalls` — Number of calls made to the provider
- `successfulCalls` — Calls that returned 200 within the timeout window
- `inFlight` — Calls currently being processed (should be 0 after test finishes)

---

## Course Context

- **Module**: 1 – Operational foundations and resilient AI endpoints
- **Clip**: 2 – Retry, timeout, and circuit breaker
- **Focus**: Understanding why a naive timeout-only strategy is insufficient
