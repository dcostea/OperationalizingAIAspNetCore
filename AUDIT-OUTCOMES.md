# Repository audit outcomes

This document summarizes the completed repository-wide audit and implementation pass.

## Module 1 — resilient AI endpoints

Fixed:

- Aligned the unprotected fake baseline with its documented `RandomServerError` default.
- Completed transient HTTP classification for 408, 429, 500, 502, 503, and 504 while preserving the `insufficient_quota` exception.
- Corrected timeout, retry-delay, circuit-sampling, and fallback documentation.
- Clarified that an outer circuit breaker samples final logical-request outcomes, not each retry attempt.
- Preserved caller cancellation instead of converting it to a fallback 200 or generic 500.
- Converted middleware logs to static structured templates.
- Materialized message sequences once so retries and fallback tiers receive stable input.

Deliberate teaching boundary:

- Strategies remain separate, visible middleware layers rather than one opaque production policy.
- The prompt-keyed fallback cache remains process-local and intentionally simple.
- Provider-directed `Retry-After` handling and distributed circuit state are deferred.

## Module 2 — cost and context control

Fixed:

- Added stable API/provider origins to rate-limit responses and exposed limiter retry metadata.
- Prevented semantic and exact caches from reusing responses across explicit `ChatOptions`.
- Prevented cached provider usage/raw continuation metadata from being replayed accidentally.
- Made token estimates use overflow-safe `long` arithmetic.
- Cloned caller-owned output options before setting maximum output tokens.
- Preserved partial usage as partial rather than converting unknown values to zero.
- Made conversation turn commits atomic after successful provider completion.
- Normalized conversation clear keys.
- Separated trusted RAG policy into a system message and delimited untrusted facts/questions.
- Added source IDs to retrieved context and validated embedding dimensions.

Deliberate teaching boundary:

- Conversation and cache state remain process-local.
- RAG uses a linear in-memory vector scan rather than a production vector database.
- Cache miss coalescing, bounded cache eviction, tenant partitioning, and durable token accounting are deferred.

## Module 3 — streaming, security, middleware, providers, observability

Fixed:

- Ensured controlled-stream producers are canceled and joined when enumeration ends abnormally.
- Made backpressure observable and corrected first-provider-update telemetry naming.
- Serialized background-response polls per job and propagated cancellation.
- Prevented browser polling overlap and added `Retry-After` to active background jobs.
- Implemented the missing prompt-injection defense sample around role/provenance separation.
- Hardened structured output validation for blank categories and non-finite/out-of-range confidence without logging raw model output.
- Kept tool audit telemetry out of model-visible tool results and tightened movement input bounds.
- Corrected Ollama/ONNX setup guidance.
- Restored the missing AI endpoint observability sample with sensitive data explicitly disabled.

Deliberate teaching boundary:

- Background jobs remain in-memory and are advanced by polling requests.
- Prompt delimiters communicate provenance but are not presented as a security boundary; authorization remains application-owned.
- Structured validation uses one provider request; bounded corrective repair is deferred.
- Observability uses an in-process teaching viewer rather than a production exporter.

## Shared libraries and tests

Fixed:

- Fake streaming now preserves exact response text and punctuation.
- Caller cancellation no longer increments fake provider failures.
- Compatible OpenAI package versions are used consistently.
- Removed the unused `ChatClientFallback` placeholder and stale generated artifacts.
- Reconciled 25 physical projects with 25 solution entries.

Coverage added:

- Fake streaming parity and cancellation accounting.
- Prompt trust-boundary separation.
- Structured validator NaN, infinity, and blank-category cases.
- OpenTelemetry emission without prompt/response content.

Validation result:

- Full solution restore/build: successful, zero warnings.
- Shared tests: 57 passed, 0 failed.
- PowerShell scripts: all parse successfully.
- Solution reconciliation: 25 entries and 25 projects.
- README links: 26 checked, none broken.
- Secret scan: no likely committed secrets or populated credentials.

## Experimental dependencies and deferred recommendations

Experimental or prerelease APIs remain where they are part of the lesson: chat reducers, provider-managed background responses/continuation tokens, Agent Framework hosting, and evolving GenAI OpenTelemetry semantic conventions.

The following production hardening was intentionally deferred because it would add infrastructure or obscure the focused learning objective:

- distributed caches, rate limits, circuit state, and job stores;
- authentication/tenant ownership for conversation and background job IDs;
- bounded cache eviction and single-flight cache population;
- durable telemetry exporters and managed observability backends;
- virtual-time abstractions for every timing-based demonstration;
- real-provider integration tests in CI;
- comprehensive streaming error-event protocols after response headers start.
