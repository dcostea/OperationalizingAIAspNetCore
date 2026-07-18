# Failure Scenarios: Operational Responses to OpenAI API Conditions

## Slide Title
**Classify the Outcome Before Choosing a Resilience Strategy**

This course uses `FakeChatClient` to demonstrate operational behavior around OpenAI API calls. The fake client models only HTTP status and message for failed calls, optional `error.code` when it affects retry behavior, and successful responses whose finish reason needs validation.

`Exception.Data["error.code"]` is sample transport used by the middleware. It is not an OpenAI API or .NET SDK contract.

## Current Scenarios

| Scenario | Enum | Simulated outcome | Operational handling |
| --- | ---: | --- | --- |
| `SlowResponse` | 1 | Local timeout; sample API maps it to 504 | Bound latency; retry carefully; fallback |
| `RandomServerError` | 2 | Provider HTTP 500 | Bounded retry; circuit breaker; fallback |
| `CyclicServerError` | 3 | Repeating provider HTTP 500 | Circuit breaker; fallback; avoid retry amplification |
| `RequestRateLimited` | 4 | Provider HTTP 429 | Backoff; local request admission control |
| `TokenRateLimited` | 5 | Provider HTTP 429 | Backoff; local token-budget admission control |
| `TruncatedResponse` | 6 | Success with `Length` finish reason | Validate completeness; do not cache as complete |
| `InsufficientQuota` | 7 | HTTP 429 with `error.code=insufficient_quota` | Do not retry; correct quota/billing or fallback |
| `ServiceUnavailable` | 8 | Sample provider HTTP 503 | Bounded retry; circuit breaker; fallback |
| `ContentFilteredResponse` | 9 | Success with `ContentFilter` finish reason | Validate output; do not classify as transient |

## Teaching Notes

### Local timeout versus API error

`SlowResponse` does not simulate an OpenAI API error response. The local timeout strategy stops waiting, and this sample API returns 504 to its own caller.

### Server-error patterns

`RandomServerError` uses `Randomness` to produce simulated HTTP 500 responses. `CyclicServerError` fails most calls and succeeds every `CyclicInterval`-th call. Together they demonstrate bounded retry, circuit-breaker state, and fallback.

### Two operational meanings of HTTP 429

`RequestRateLimited` and `TokenRateLimited` represent temporary rate-window exhaustion and do not invent an `error.code`. `InsufficientQuota` adds `error.code = "insufficient_quota"`, allowing the classifier to avoid retries that cannot fix account quota or billing availability.

### Focused service-unavailable simulation

`ServiceUnavailable` uses HTTP 503 without inventing an `error.code`. Treat this as the fake-provider contract used by the lesson, not as a complete OpenAI API error taxonomy.

### Successful responses still need validation

`TruncatedResponse` and `ContentFilteredResponse` are successful calls with finish reasons that require output validation. They are not transient provider errors.

## Presenter Sequence

1. Separate OpenAI API responses from local resilience outcomes.
2. Compare temporary rate limiting with non-transient `insufficient_quota`.
3. Compare random and cyclic server errors to explain retry and circuit-breaker responsibilities.
4. Finish with successful-but-incomplete responses to show why HTTP success alone is insufficient.
