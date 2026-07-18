# Failure Scenarios: Six Operational Cards

## Card 1: SlowResponse

**Enum**: `SlowResponse = 1`  
**SIMULATES**: A provider call exceeding the local attempt timeout.  
**HANDLE WITH**: Timeout, bounded retry, fallback.  
**KEY DISTINCTION**: The sample API produces 504; OpenAI did not return that response.

---

## Card 2: RandomServerError

**Enum**: `RandomServerError = 2`  
**SIMULATES**: Intermittent OpenAI API HTTP 500 responses controlled by `Randomness`.  
**HANDLE WITH**: Exponential-backoff retry, circuit breaker, fallback.  
**KEY DISTINCTION**: Retry is bounded; repeated failures must not amplify load indefinitely.

---

## Card 3: CyclicServerError

**Enum**: `CyclicServerError = 3`  
**SIMULATES**: A persistent pattern where most HTTP 500 calls fail and every `CyclicInterval`-th call succeeds.  
**HANDLE WITH**: Circuit breaker and fallback, with bounded retry inside the pipeline.  
**KEY DISTINCTION**: A retryable status can still form an unhealthy cross-request pattern.

---

## Card 4: Rate Limited

**Enums**: `RequestRateLimited = 4`, `TokenRateLimited = 5`  
**SIMULATES**: Temporary OpenAI API HTTP 429 rate-window exhaustion.  
**HANDLE WITH**: Backoff and local request/token admission control.  
**KEY DISTINCTION**: A provider 429 is different from a request rejected locally before any provider call.

---

## Card 5: InsufficientQuota

**Enum**: `InsufficientQuota = 7`  
**SIMULATES**: HTTP 429 with `error.code = "insufficient_quota"`.  
**HANDLE WITH**: Do not retry; correct quota/billing availability or use a deliberate fallback.  
**KEY DISTINCTION**: The payload code distinguishes this from temporary 429 rate limiting.

---

## Card 6: ServiceUnavailable

**Enum**: `ServiceUnavailable = 8`  
**SIMULATES**: The sample provider returning HTTP 503 without an invented `error.code`.  
**HANDLE WITH**: Bounded retry, circuit breaker, fallback.  
**KEY DISTINCTION**: This is a focused fake-provider behavior, not a complete OpenAI error taxonomy.

---

## Successful Outcomes Requiring Validation

- `TruncatedResponse = 6`: successful response with `Length`; do not treat or cache it as complete.
- `ContentFilteredResponse = 9`: successful response with `ContentFilter`; validate output instead of retrying automatically.

## Presenter Notes

1. Use only OpenAI API HTTP responses and the `error.code` payload field when discussing provider errors.
2. Do not describe `Exception.Data` as an OpenAI API or SDK contract; it is sample transport.
3. Keep local timeout, rate-limiter, token-budget, and circuit-breaker outcomes visibly separate from provider responses.
4. Emphasize that status 429 needs payload context: temporary rate limiting and `insufficient_quota` require different operational actions.
