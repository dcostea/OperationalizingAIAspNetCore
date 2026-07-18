# Failure Scenarios: 6 Cards for Single Slide

## Slide Layout: 2 Rows × 3 Columns

Each card follows this format:
```
╔════════════════════════════════════╗
║  [ICON]  SCENARIO TITLE            ║
╟────────────────────────────────────╢
║  SIMULATES:                        ║
║  [Brief description of what       ║
║   scenario models]                 ║
╟────────────────────────────────────╢
║  FIXES:                            ║
║  • [Example problem 1]             ║
║  • [Example problem 2]             ║
║  • [Example problem 3]             ║
╚════════════════════════════════════╝
```

---

## CARD 1: SlowResponse
**Enum**: `SlowResponse = 3`  
**Color**: 🟢 Green (Transient)

**SIMULATES:**
Provider working but response exceeds timeout threshold.

**FIXES:**
• Recognize latency spikes under high load
• Distinguish client timeout from provider delays
• Implement timeout as first defense layer

---

## CARD 2: ServiceUnavailable
**Enum**: `ServiceUnavailable = 8`  
**Color**: 🟢 Green (Transient)

**SIMULATES:**
OpenAI engine overload; returns HTTP 503.

**FIXES:**
• Identify temporary provider-capacity failures
• Retry after a brief wait
• Trigger circuit-breaker and fallback strategies

---

## CARD 3: TransientServerError (via RandomServerError, FailureProbability=1.0)
**Enum**: `RandomServerError = 7` with `FailureProbability: 1.0`  
**Color**: 🟢 Green (Transient)

**SIMULATES:**
Temporary HTTP 500 that clears within seconds.

**FIXES:**
• Recognize transient errors (connection pool, deadlocks)
• Apply exponential backoff retry patterns effectively
• Prevent cascading failure amplification

---

## CARD 4: RequestRateLimited
**Enum**: `RequestRateLimited = 1`  
**Color**: 🟡 Yellow (Not a Failure)

**SIMULATES:**
Request or token rate limit reached; provider returns HTTP 429.

**FIXES:**
• Distinguish quota signals from failures
• Implement quota-aware backoff strategies
• Design token budgets for LLM APIs

---

## CARD 5: InsufficientQuota
**Enum**: `InsufficientQuota = 7`  
**Color**: 🔴 Red (Non-transient)

**SIMULATES:**
Credits or maximum monthly spend exhausted; provider returns HTTP 429.

**FIXES:**
• Distinguish quota exhaustion from rate limiting
• Avoid retries that cannot recover
• Correct billing or usage limits

---

## CARD 6: IntermittentServerError
**Enum**: `IntermittentServerError = 6`  
**Color**: 🔴 Red (Persistent Pattern)

**SIMULATES:**
Repeating failure pattern (75% fail rate, persistent).

**FIXES:**
• Distinguish transient from persistent patterns
• Open circuit breaker to stop waste
• Implement graceful fallback degradation

---

## Slide Presenter Notes

### Color Coding
- **🟢 Green (Scenarios 1–5, 8)**: Transient faults—usually recoverable with retry/circuit breaker/fallback
- **🟡 Yellow (Scenario 4 only)**: Not a failure—it's an operational signal (429 = respect the quota)
- **🔴 Red (Scenario 6 only)**: Persistent pattern—looks transient but isn't; circuit breaker + fallback are non-negotiable

### Key Teaching Points
1. **Scenario 1 vs. 2**: Don't confuse slow latency with a documented 503 overload response
2. **Scenario 3**: The "retry sweet spot"—this is what exponential backoff is designed for
3. **Scenario 4**: Not a failure; it's a signal. Respect it by backing off or upgrading
4. **Scenario 5**: A 429 can be permanent quota exhaustion; do not retry it like rate limiting
5. **Scenario 6**: The cascading failure risk. Why circuits breaker + fallback exist

### How to Present
1. Show the 6 cards side-by-side
2. Walk through each in order (1→6)
3. Link back to the resiliency modules:
   - Card 1: Module 1 (Timeout)
   - Cards 1–3: Module 2 (Retry)
   - Cards 1, 3, 6: Module 3 (Circuit Breaker)
   - All cards: Module 3b (Fallback)
4. Emphasize: "You'll see all 6 of these in the stress tests. Let's run them live."

### Interactive Demo Mapping
After presenting cards, show the live demos:

```
Card 1 (SlowResponse):           Module 1 → stress.ps1
Card 2 (ServiceUnavailable):     Module 2 → stress.ps1 + env var override
Card 3 (TransientServerError, RandomServerError FailureProbability=1.0):   Module 2 → stress.ps1
Card 4 (RequestRateLimited):     Module 2 → (observe /stats for 429 rejections)
Card 5 (InsufficientQuota):      Module 2 → verify no retry occurs
Card 6 (IntermittentServerError):Module 3b → stress.ps1 (observe circuit open + fallback tiers)
```

---

## PowerPoint/Slide Deck Tips

### Layout in Design Software
1. **Canvas Size**: 16:9 widescreen
2. **Grid**: 2 rows × 3 columns
3. **Card Dimensions**: ~300px × 280px (adjust to fit)
4. **Spacing**: 20px gutters between cards
5. **Background**: Light gray (#F5F5F5) for cards; white slide background
6. **Typography**:
   - Card title: Bold 16–18px
   - "SIMULATES:" label: Bold 12px, uppercase
   - Bullet text: Regular 11px, line-height 1.4
   - "FIXES:" label: Bold 12px, uppercase

### Card Visual Hierarchy
- **Header (color-coded border)**:
  - 🟢 Green line for transient (cards 1–5, 8)
  - 🟡 Yellow line for rate limit (card 4)
  - 🔴 Red line for persistent (card 6)
- **Icon** (optional; can use emoji or SVG):
  - 🐢 Slow
  - ⏰ Timeout
  - 💥 Error
  - 🚫 Rate Limit
  - 📡 Network
  - 🔄 Intermittent

### Animation (if using slides)
- **Fade in** each card sequentially (0.3s delay)
- **Highlight** current card being discussed (box shadow or opacity)
- After presenting all 6, show a **"Let's see these live"** transition slide with module mappings

---

## Speaker Script (Optional)

> "We've covered timeout, retry, circuit breaker, and fallback. Now let's see **what they protect you from**. Here are the 6 most common failure scenarios you'll encounter with AI providers.
>
> Card 1: SlowResponse—the provider is working but slow. Your timeout catches it.
>
> Card 2: ServiceUnavailable—the OpenAI engine is overloaded. HTTP 503 is transient, so retry briefly and protect the dependency with a circuit breaker.
>
> Card 3: TransientServerError (RandomServerError with FailureProbability=1.0)—the 'happy path' transient. HTTP 500 that clears in milliseconds. This is what retry is designed for.
>
> Card 4: RequestRateLimited—not a failure, it's a signal. The provider is saying 'you've exceeded quota.' Respect it.
>
> Card 5: InsufficientQuota—HTTP 429 has a different meaning here: billing or usage capacity is exhausted, so retries cannot recover.
>
> Card 6: IntermittentServerError—this looks like Card 3, but it's a persistent pattern. 75% of requests fail in a repeating cycle. Why circuit breaker and fallback matter: retry makes this worse (amplification). Fail fast, degrade gracefully.
>
> Now let's run the stress tests and see all 6 of these in action. Each module you programmed handles a different combination of these scenarios. Let's trace through them."

