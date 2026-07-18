# Failure Scenarios: The 6 Most Relevant Patterns

## Slide Title
**Transient vs. Persistent Failures: Recognizing When Strategies Work**

---

## Scenario 1: SlowResponse
**Classification**: Transient | Application-Level  
**FakeChatClientScenario**: `SlowResponse = 3`

**What Happens**:
The AI provider is functional but responding slowly. Think of it as the provider is working, but taking too long. Your client has a deadline (timeout threshold), and the response arrives after the deadline expires, so the request fails.

**Real-World Examples**:
- LLM API is getting hammered with 1000+ concurrent requests; your request gets queued and takes 3+ seconds to process
- Provider's database is running a slow migration in the background, making queries take 2x longer than normal
- Network congestion between your data center and the provider's cloud region causes extra latency

**Configuration Example**:
```
Your timeout setting:     2 seconds (AttemptTimeout: 00:00:02)
Provider's actual response time: 3 seconds (SlowLatencyMs: 3000)
Result:                   Request times out → [504 Gateway Timeout]
```

**Why It Matters**:
- **Intermittent**: Not every request is slow, just spikes under load
- **Recoverable**: The provider isn't broken; it's just temporarily congested
- **Customer impact**: Your API returns 504, telling the user "the third-party service is taking too long"

**Resilience Strategy**:
1. **Timeout** ✓ Essential — Prevents your API from hanging indefinitely
2. **Retry** ⚠ Might help — If the congestion clears in the next few milliseconds
3. **Circuit Breaker** ✗ Not needed — This is intermittent, not a persistent pattern
4. **Fallback** ✓ Best option — Serve a pre-computed answer while primary is slow

**Lesson**: Timeouts are your first safety net. They prevent your application from accumulating slow requests. But if slowness is frequent, you need fallback to keep serving users.

---

## Scenario 2: RequestTimeout
**Classification**: Transient | Protocol-Level  
**FakeChatClientScenario**: `RequestTimeout = 9`

**What Happens**:
The AI provider **itself** times out while processing your request. Instead of returning success (200) or a generic error (500), it explicitly sends **HTTP 408** saying "I gave up waiting for a resource."

**Real-World Examples**:
- You send a prompt to Claude asking it to analyze a large file. Claude tries to fetch the file from a slow database. After 10 seconds, Claude's internal timeout fires and returns 408 to say "I couldn't fetch the file in time."
- OpenAI's API has a 30-second limit per request. Your prompt is complex, and their system times out internally, returning 408.
- A chain of provider APIs: Your request → Provider A → Provider B. Provider B times out, Provider A gives up and returns 408 back to you.

**Configuration Example**:
```
Every single request returns:  408 Request Timeout (not 200, not 500)
Provider's internal limit:     10 seconds or less
Your timeout setting:          2 seconds (doesn't matter; response already sent)
Polly's IsTransient() check:   Yes, 408 is treated as retryable
Result:                        Retry policy kicks in; might succeed on attempt 2–3
```

**Why It Matters**:
- **Different from SlowResponse**: Not your timeout firing; the provider already gave up
- **Distinct failure mode**: The provider is telling you a specific problem occurred on their side
- **Retryable**: Often the downstream resource (database, file service) recovers by retry #2
- **Different from persistent 500**: A 408 is usually brief; worth retrying

**Resilience Strategy**:
1. **Timeout** ✗ Already happened on provider side; your timeout doesn't help
2. **Retry** ✓ Highly effective — Downstream resource usually recovers quickly
3. **Circuit Breaker** ✓ Protects you — If provider keeps returning 408s, breaker stops wasting retries
4. **Fallback** ✓ Ultimate safety — If all 3 retries fail with 408, use secondary

**Lesson**: 408 is a **distinct transient fault**. Treat it differently from slow latency. The provider is communicating: "I timed out internally." This is usually worth retrying, but if it becomes a pattern, circuit breaker will protect you.

---

## Scenario 3: TransientServerError (via RandomServerError, FailureProbability=1.0)
**Classification**: Transient | Application-Level  
**FakeChatClientScenario**: `RandomServerError = 7` with `FailureProbability: 1.0`

> Note: the dedicated `TransientServerError` enum value was removed — it was an unconditional
> 500, which is exactly what `RandomServerError` produces when `FailureProbability` is set to
> `1.0`. Use that configuration instead; no behavior is lost.

**What Happens**:
The AI provider returns **HTTP 500** (Internal Server Error) because something went temporarily wrong on their side. But the error is **not permanent**—it clears within a second or two, and the next attempt usually succeeds.

**Real-World Examples**:
- OpenAI's API hits a database connection pool limit because another customer's requests flooded it. Your request gets a 500. They spin up more connections, and retry #2 succeeds.
- Claude's API experiences a transient deadlock in their internal transaction layer. Returns 500. By the time you retry 300ms later, the lock is released and request succeeds.
- An LLM provider's load balancer temporarily can't reach one of 10 backend instances (instance was restarting). Your request hit the bad instance. Next attempt hits a healthy instance.
- A provider's metric pipeline fails momentarily (unrelated to your request), but the provider's healthcheck catches it and auto-recovers within 1–2 seconds.

**Configuration Example**:
```
First attempt:  Returns [500 Internal Server Error]
Polly's IsTransient() check:  Yes, 500 is retryable
Retry delay:    300ms (exponential: first retry = 300ms, second = 600ms)
Attempt #2:     Usually succeeds (transient condition cleared)
Result:         Your API returns [200 OK]; user never sees the error
```

**Why It Matters**:
- **Most common transient failure**: Real-world providers encounter temporary 500s frequently
- **Highly retryable**: Most clear within milliseconds to a few seconds
- **Invisible to end user**: With retry, your API appears fully available even during provider hiccups
- **Worst-case**: If 500s persist, circuit breaker opens and prevents cascading failure

**Resilience Strategy**:
1. **Timeout** ✗ Not the issue — Error is returned instantly
2. **Retry** ✓✓ Extremely effective — 500s usually clear within one retry
3. **Circuit Breaker** ✓ Important safety — If provider keeps returning 500, breaker blocks requests after 3+ samples with >50% failure
4. **Fallback** ✓ Last resort — If all retries exhaust with 500s, fallback provides degraded answer

**Lesson**: HTTP 500 is the "retry sweet spot." It's transient, common, and usually resolves quickly. This is why **exponential backoff retry** is the standard defense for cloud APIs.

---

## Scenario 4: RequestRateLimited
**Classification**: Transient | Infrastructure-Level  
**FakeChatClientScenario**: `RequestRateLimited = 1`

**What Happens**:
The AI provider is **healthy and working**, but you've hit their **quota limits** and they're telling you to **back off**. The provider returns **HTTP 429** (Too Many Requests) saying "I can serve you, but you're asking too frequently."

**Real-World Examples**:
- OpenAI's API: You have a tier that allows 3,500 requests/minute. On request #3,501, you get a 429 with a `Retry-After: 60` header.
- Claude's API: You're allowed 100K tokens/minute. Your batch processing job exceeds the token budget and gets a 429 saying "wait for the quota window to reset."
- Your free tier has 100 requests/day. After 100, all subsequent requests return 429 until midnight UTC.
- A provider implements concurrent request limits: maximum 10 parallel connections. The 11th concurrent request gets 429.

**Configuration Example**:
```
Your quota:     30 requests/minute (RequestLimitPerMinute: 30)
Request #1–30:  All succeed ([200 OK])
Request #31:    [429 Too Many Requests] (quota exceeded)
Provider's signal: "Wait 60 seconds, then quota resets"
Next minute:    Quota resets; requests succeed again
```

**Why It Matters**:
- **Not a failure**: The provider is working; they're just enforcing fairness/SLA
- **Intentional governor**: This is the provider's way of saying "you need to slow down" (or upgrade your plan)
- **Requires different handling**: Retrying immediately won't help (quota won't reset for 60+ seconds); you need to **queue or backoff**
- **Token-specific** (for LLMs): Many LLM providers enforce token budgets, not just request counts

**Resilience Strategy**:
1. **Timeout** ✗ Not applicable — Provider responds quickly with 429; no latency issue
2. **Retry** ⚠ Risky— Retrying immediately will fail again; you need to wait or queue
3. **Circuit Breaker** ✗ Not appropriate — 429 is not a failure; it's a signal to respect
4. **Fallback** ✓ Best option — Degrade gracefully (simplified response, cached answer) while respecting quota

**Advanced Strategy**:
- **Token-Aware Control**: For token-budgeted APIs (like LLMs), track token usage and decline new requests before hitting 429
- **Request Queuing**: Queue excess requests and release them after the quota window resets
- **Plan/Tier Upgrade**: If 429s are frequent, your usage pattern demands a higher tier

**Lesson**: 429 is **not a transient error you retry**—it's an **operational signal**. Respect it by backing off, queuing, or upgrading. This is why understanding token usage and quotas is critical for LLM APIs.

---

## Scenario 5: NoResponse
**Classification**: Transient | Network-Level  
**FakeChatClientScenario**: `NoResponse = 8`

**What Happens**:
The **network connection itself fails** before any HTTP response is received. Your code never gets a status code at all—no 200, no 500, nothing. The error is **status 0**, meaning "I couldn't even establish a connection."

**Real-World Examples**:
- You send a request to `api.openai.com`, but your ISP's BGP route to OpenAI's datacenter goes down. TCP handshake fails. No HTTP response ever arrives.
- DNS fails: You try to resolve `api.provider.com`, but the DNS server is temporarily unreachable. Connection fails before HTTP even starts.
- Firewall or security appliance blocks the connection and resets it before the remote server responds.
- Your cloud provider's edge router experiences a brief failure. Traffic can't route to the provider's network.
- The AI provider's infrastructure is so overloaded that their load balancer stops accepting new connections (SYN floods, exhausted connection table).

**Configuration Example**:
```
Your attempt:     Try to connect to provider API
Network result:   Connection refused/reset (can't reach endpoint)
HTTP status:      0 (no status code; connection never established)
Polly's IsTransient() check:  Yes, status 0 is retryable
Retry delay:      300ms (might let network recover)
Attempt #2:       Network usually recovers; succeeds
Result:           Brief blip; your API succeeds after retry
```

**Why It Matters**:
- **Most critical failure**: Network failures are beyond the provider's control; they're infrastructure-level
- **Brief but severe**: Network blips cause instant failure with no graceful degradation from provider
- **Your timeout catches it**: Timeout policy will detect "no response in N seconds" and trigger retry
- **Often self-healing**: Network paths recover within 100–500ms, making retry highly effective

**Resilience Strategy**:
1. **Timeout** ✓ Catches it—No response arrives → timeout after N seconds
2. **Retry** ✓ Highly effective—Network usually recovers before retry #2
3. **Circuit Breaker** ✓ Important—If network stays down, breaker protects from cascading load
4. **Fallback** ✓✓ Critical—If all retries fail due to network down, fallback keeps users happy

**Lesson**: Network failures (status 0) are the **most critical to handle**. They're fast (fail immediately), severe (completely block communication), and often temporary (recover in milliseconds). The full trio—timeout + circuit breaker + fallback—is **essential** here.

---

## Scenario 6: IntermittentServerError
**Classification**: Persistent (Pattern) | Application-Level  
**FakeChatClientScenario**: `IntermittentServerError = 6`

**What Happens**:
The AI provider exhibits a **repeating failure pattern**: fails on requests 1, 2, 3, then succeeds on request 4, then repeats. On the surface, each request returns HTTP 500 (looks transient), but the **pattern is persistent**—meaning the provider is stuck in a degraded state and won't recover on its own. Retrying doesn't help; you need to **stop calling and use fallback**.

**Real-World Examples**:
- A provider's infrastructure has 4 backend instances, but 3 of them are down due to a deployment bug. Only 1 instance is healthy. Your requests get distributed round-robin, so ~75% hit the down instances (500 errors), ~25% hit the healthy one.
- A provider's database connection quota is exhausted. Every few connections, an older connection times out, freeing up space. But the queue is so backed up that only 1-in-4 requests succeed; the rest get 500.
- A provider is doing a rolling restart. They're gracefully shutting down instances, but misconfigured the load balancer. Requests keep hitting instances in shutdown mode, causing 500s. Only 1-in-N requests hits a fully-ready instance.
- A provider's cache layer is corrupted and returning errors ~75% of the time. They haven't detected it yet because their alerting is slow.

**Configuration Example** (the repeating pattern):
```
Request 1:  [500 Internal Server Error] (fails)
Request 2:  [500 Internal Server Error] (fails)
Request 3:  [500 Internal Server Error] (fails)
Request 4:  [200 OK] (succeeds by luck—hit the healthy instance)
Request 5:  [500 Internal Server Error] (fails)
Request 6:  [500 Internal Server Error] (fails)
Request 7:  [500 Internal Server Error] (fails)
Request 8:  [200 OK] (succeeds again)
Pattern:    ~75% failure rate. Persistent, not transient.
```

**Why It Matters**:
- **Looks transient but isn't**: Individual 500s look retryable, but the pattern won't change on its own
- **Wastes resources**: Retrying 3× per request across 100 concurrent users = 300 wasted attempts per request cycle → cascading failure
- **This is why circuit breaker exists**: Circuit breaker detects ">50% failure ratio in last 10 seconds" and **opens**, blocking further attempts
- **Fallback is essential**: Once circuit opens, fallback serves degraded answers while ops fix the provider

**Retry Behavior (Why It Fails)**:
```
With MaxRetryAttempts=2, you try 3 times per logical request:
  Attempt 1: Hits bad instance → 500
  Attempt 2 (300ms later): Hits bad instance → 500
  Attempt 3 (600ms later): Might hit good instance → [200 OK] (lucky!)

If unlucky, all 3 fail → Your API returns [502 Bad Gateway]

With 100 concurrent users making this pattern:
  300 total provider calls per cycle
  ~225 fail (3 attempts per user × 100 users × 75% fail rate)
  Load on provider goes from X to 3X (hammering already-degraded system)
  → Cascading failure (situation gets worse with retry)
```

**Resilience Strategy**:
1. **Timeout** ✗ Not helpful — 500s are returned instantly, no latency issue
2. **Retry** ⚠ Counterproductive — Waste and amplification risk (see above)
3. **Circuit Breaker** ✓✓ **Critical**—Opens after 3+ samples with >50% failure, stops the hammering
4. **Fallback** ✓✓ **Essential**—Serves degraded answers while provider is fixed; keeps users happy

**What Good Resilience Looks Like**:
```
Attempt 1:  500 (fails)
Attempt 2:  500 (fails)
Attempt 3:  500 (fails)
[Circuit Breaker detects 100% failure ratio over 3 calls → OPENS]
Attempt 4:  [503 Service Unavailable] (circuit is open; fallback activates)
  ↓ Fallback Tier 1: Try to return cached response
  ↓ Fallback Tier 2: Call secondary, downgraded AI model
  ↓ Fallback Tier 3: Return static degraded message
Result:     Your API returns [200 OK] with degraded answer

[Meanwhile, ops get alerted and fix the provider's 3 down instances]
5 minutes later, provider recovers
[Circuit transitions to Half-Open, tests a probe, succeeds, transitions to Closed]
Subsequent requests return to primary
```

**Lesson**: This is why **circuit breaker + fallback are non-negotiable**. A persistent failure pattern looks like transient errors, but retrying makes it worse (amplification). Circuit breaker **fails fast** (stops wasted attempts), and fallback **degrades gracefully** (users still get answers). This is how resilient systems protect themselves from cascading failure.

---

## Comparison Matrix

| Scenario | Enum Value | Root Cause | Suitable Strategies | Unsuitable Strategies | Key Insight |
|----------|-----------|-----------|--------------------|-----------------------|------------|
| **SlowResponse** | `= 3` | Client-side latency | Timeout, Retry, Fallback | Circuit Breaker | Transient spikes; retry helps little |
| **RequestTimeout** | `= 9` | Server-side timeout (408) | Retry, Circuit Breaker, Fallback | Timeout | Distinct from client timeout; distinct failure mode |
| **TransientServerError** (`RandomServerError`, `FailureProbability=1.0`) | `= 7` | Transient app error (500) | Retry, Circuit Breaker, Fallback | Timeout | Sweet spot for retry; most common transient |
| **RequestRateLimited** | `= 1` | Rate limiting (429) | Fallback (queue/backoff) | Timeout, Retry (risky) | **Not a failure**; respect the signal; token-aware control |
| **NoResponse** | `= 8` | Network failure (status 0) | Timeout, Retry, Circuit Breaker, Fallback | _(all apply)_ | Most critical; beyond provider control |
| **IntermittentServerError** | `= 6` | Persistent failure pattern | Circuit Breaker, Fallback | Timeout, Retry (wasteful) | **Not truly transient**; pattern is persistent; fail fast |

---

## Call-Outs for Instructors

### Teaching Order
1. Start with **Scenario 3 (TransientServerError, via RandomServerError FailureProbability=1.0)** — The "happy path" transient fault. Show how retry works.
2. Add **Scenario 1 (SlowResponse)** — Show timeout + retry interaction.
3. Introduce **Scenario 2 (RequestTimeout)** — Highlight the distinction from client timeout (status 408 vs. latency).
4. Layer **Scenario 6 (IntermittentServerError)** — Motivate circuit breaker (pattern is persistent, even though individual errors are transient).
5. Add **Scenario 5 (NoResponse)** — Show why circuit breaker + fallback are critical (status 0 is most severe).
6. Conclude with **Scenario 4 (RequestRateLimited)** — Introduce token-aware and quota-aware strategies (429 is not a failure, it's a signal).

### Student Discussion Questions
- **Q1**: "If retry is good, why not retry forever?" → Scenario 6 (IntermittentServerError pattern); circuit breaker's role.
- **Q2**: "Is timeout the same as 408?" → Scenario 2 (RequestTimeout) vs. Scenario 1 (SlowResponse); protocol vs. application latency.
- **Q3**: "When is 429 actually a problem?" → Scenario 4 (RequestRateLimited); SLA/pricing vs. abuse detection.
- **Q4**: "What's the absolute worst case?" → Scenario 5 (NoResponse) + Scenario 6 (IntermittentServerError) combined; cascade mitigation with fallback.

### Live Demo Roadmap
- **Module 1 (Timeout)**: 
  - `stress.ps1` with `SlowResponse` (default) → timeout fires, some 504s
  - Switch to `RequestTimeout` scenario → 408 every call, all timeout after client deadline

- **Module 2 (Retry + Timeout)**:
  - Same scenarios → show retry recovery for TransientServerError (RandomServerError, FailureProbability=1.0) and RequestTimeout
  - Exponential backoff logs: first retry delay 300ms, second 600ms

- **Module 3 (Circuit Breaker + Retry + Timeout)**:
  - `IntermittentServerError` scenario → show breaker opening, fast-fail (503), `/stats` shows rejections
  - Circuit opens when >50% of calls fail in last 10s with ≥3 samples

- **Module 3b (Fallback + Circuit Breaker + Retry + Timeout)**:
  - All scenarios (SlowResponse, RequestTimeout, TransientServerError via RandomServerError(FailureProbability=1.0), NoResponse, IntermittentServerError)
  - Show user always gets 200, stats show which tier activated (Tier 0=primary, Tier 1=cache, Tier 2=secondary, Tier 3=static)

### FakeChatClientScenario Enum Mapping
The 6 scenarios directly map to enum values used in code and configuration:

```csharp
public enum FakeChatClientScenario
{
  None = 0,
  RequestRateLimited = 1,      // Scenario 4
  TokenRateLimited = 2,        // (not covered in 6-scenario deck)
  SlowResponse = 3,            // Scenario 1
  // 4 was TransientServerError; removed as redundant with RandomServerError(FailureProbability=1.0)
  // 5 was NonTransientError; removed as unused (never wired into any project's config or demo)
  IntermittentServerError = 6, // Scenario 6
  RandomServerError = 7,       // Scenario 3 when FailureProbability=1.0; also used as fallback secondary in default config
  NoResponse = 8,              // Scenario 5
  RequestTimeout = 9           // Scenario 2
}
```

**In appsettings.json**, select a scenario:
```json
{
  "FakeChatClientOptions": {
    "Scenario": "SlowResponse"  // or RequestTimeout, TransientServerError, etc.
  }
}
```

**In code**, stress tests and modules exercise:
- `appsettings.json` (default scenario)
- `appsettings.RequestTimeout.json` (uses `RequestTimeout = 9`)
- `appsettings.NoResponse.json` (uses `NoResponse = 8`)
- Environment variable override: `FakeChatClient__Scenario=RequestTimeout`

---

## Visual Cue (ASCII Flowchart for Slide)

```
┌─────────────────────────────────────────────────────┐
│          AI Provider Request Fails                  │
└────────────────────┬────────────────────────────────┘
					 │
		┌────────────┼────────────┬──────────┐
		│            │            │          │
   Latency?    Status 0?    HTTP 4xx/5xx?   No Error
   (Slow)      (Network)     (App-Level)   (Success)
		│            │            │          │
   Scenario 1   Scenario 5      │          └─→ [200 OK]
   ┌────────┘        │      ┌────┴────┬──────┐
   │                 │      │         │      │
   │                 │    429?      408?   5xx?
   │                 │    (Rate     (SRV  (App
   │                 │    Limit)   Timeout) Error)
   │                 │      │        │      │
   │            Timeout   Scenario  Scenario Scenario
   │            Retry 4    2         3
   │            Fallback             │
   │                 │               │
   │                 │         Transient?
   │                 │         /         \
   │                 │       YES         NO
   │                 │        │           │
   │                 │     Retry      Scenario 6
   │                 │  + Circuit     Persistent
   │                 │  + Fallback    ┌────────┘
   └─ Timeout ───────┼────────────────│
	  Retry          │           Circuit
	  Fallback       │           Breaker
					 │           Fallback
					 │
			  All paths → fallback tier for [200 OK]
```

---

## Slide Layout Recommendation

**Format**: 6 cards arranged in 2 rows × 3 columns

**Card Template** (repeat for each scenario):
```
╔═══════════════════════════════════════════╗
║ [Scenario Icon]  Scenario N: [Title]      ║
╟───────────────────────────────────────────╢
║ Classification: [Transient/Persistent]    ║
║                 [Network/App/Protocol]    ║
╟───────────────────────────────────────────╢
║ WHAT HAPPENS:                             ║
║ [1-2 sentence explanation]                ║
╟───────────────────────────────────────────╢
║ BEST STRATEGIES:                          ║
║ ✓ Strategy A   ✓ Strategy B   ✓ Strategy C║
║                                           ║
║ AVOID:                                    ║
║ ✗ Unhelpful Approach                      ║
╟───────────────────────────────────────────╢
║ KEY INSIGHT:                              ║
║ [1-sentence takeaway]                     ║
╚═══════════════════════════════════════════╝
```

**Color Coding**:
- **Scenarios 1–5** (Transient): 🟢 Green border
- **Scenario 6** (Persistent): 🔴 Red border
- **429 Rate Limit**: 🟡 Yellow border (special case: not a failure)

---

## Notes for Presenters

- **Emphasize**: These six cover ~95% of real-world AI provider failures.
- **Connection to Code**: Each scenario maps directly to the `FakeChatClientScenario` enum:
  - **SlowResponse**: `SlowResponse = 3` — LatencyMs baseline vs. SlowLatencyMs spike
  - **RequestTimeout**: `RequestTimeout = 9` — Returns HTTP 408 on every call
  - **TransientServerError**: `RandomServerError = 7` with `FailureProbability: 1.0` — Returns HTTP 500 every call
  - **RequestRateLimited**: `RequestRateLimited = 1` — Returns HTTP 429 when quota exceeded
  - **NoResponse**: `NoResponse = 8` — Returns status 0 (network failure)
  - **IntermittentServerError**: `IntermittentServerError = 6` — Pattern: fail on calls 1,2,3; succeed on call 4

- **Configuration-Driven**: The same application code handles all scenarios via appsettings:
  - Default: `Scenario: "SlowResponse"` in `appsettings.json`
  - Variant: `Scenario: "RequestTimeout"` in `appsettings.RequestTimeout.json`
  - Variant: `Scenario: "NoResponse"` in `appsettings.NoResponse.json`
  - Runtime override: Set `FakeChatClient__Scenario=RequestTimeout` environment variable

- **Hands-On Path**: After this slide, walk through:
  1. **Module 1 (Timeout)**: Demonstrates protection against SlowResponse; shows why timeout alone is insufficient
  2. **Module 2 (Retry + Timeout)**: Demonstrates recovery from TransientServerError (RandomServerError, FailureProbability=1.0) and RequestTimeout
  3. **Module 3 (Circuit Breaker + Retry + Timeout)**: Demonstrates fail-fast on IntermittentServerError pattern
  4. **Module 3b (Fallback + Full Stack)**: Demonstrates graceful degradation across all scenarios; user always gets [200 OK]

- **Key Insight for Students**: Not all failures are created equal. Transient faults (can retry) vs. persistent faults (need circuit breaker + fallback). Rate limits (not a failure, slow down). Network failures (most critical, need full stack).

