# Module 2 recording runbook

Start only one project at a time. **Scalar and existing Serilog logs are the primary recording surface.** Do not include `/stats` unless a specific teaching question cannot be answered from responses and logs. Use synthetic prompts and keep keys out of recordings.

Fake-provider samples are credential-free. Mixed and real-provider samples incur cost; generated text, summary quality, and embedding scores are model-dependent. The automated tests use doubles to verify mechanics, not to establish real-model quality or savings.

## Demo classification

Clip numbers below match the solution folders.

| Clip | Project | Provider mode | Recording use |
| --- | --- | --- | --- |
| 02 | `RateLimiting` | Fake chat | Provider rejection versus API rejection |
| 04 | `TokenBudgetControl` | Fake chat | Estimated token admission |
| 06 | `ResponseCache` | Fake chat | Exact answer reuse |
| 06 | `SemanticResponseCache` | OpenAI embeddings + fake chat | Exact-first semantic answer reuse |
| 08 | `ChatContextReduction` | OpenAI chat | Full, trimmed, and summarized input |
| 10 | `RagContextControl` | OpenAI embeddings + chat | Select facts without sending the full index |

Numbered HTTP logs count endpoint-handler invocations, not SDK HTTP attempts. Rate-limit rejections occur before the handler and therefore have no handler request number. Cache and token-budget decisions occur inside the handler's chat call.

## Clip 02: request rate limiting — fake provider

Follow [RateLimiting/README.md](RateLimiting/README.md). Open Scalar at `http://localhost:49481/scalar` or the profile's trusted HTTPS address.

- Start fresh. Send six unprotected requests inside ten seconds: five successes, then provider `429`.
- Wait at least eleven seconds with no traffic. Send four protected requests inside one window: three successes, then API `429`.
- Show response source, `Retry-After`, and the middleware rejection log without a handler request log.

This is a shared per-process limiter, not per-caller fairness. Restart for a clean repeat; independent API/provider windows can produce different outcomes if the sequence spans a boundary.

## Clip 04: estimated chat-token admission — fake provider

Follow [TokenBudgetControl/README.md](TokenBudgetControl/README.md). Open Scalar at `http://localhost:49483/scalar` or trusted HTTPS.

- Compare a four-character prompt (six reserved tokens) with a 20-character prompt (ten reserved tokens), restarting between them.
- Restart, then send two distinct 20-character prompts inside one 10-second window to fill the 20-token budget.
- Send a third prompt, or repeat an earlier one: either is rejected locally because this sample has no response cache.
- Inspect admission/rejection logs and Problem Details; no `/stats` call or script is needed.

The output allowance is an estimate, not an output cap. Keep caching separate so hits cannot hide whether the token budget admitted provider-bound work.

## Clip 06: exact response cache — fake provider

Follow [ResponseCache/README.md](ResponseCache/README.md). No credentials are needed. Open Scalar at `http://localhost:59159/scalar` or trusted HTTPS.

- Fresh cache: `Explain exponential backoff` produces `MISS` and `ITEM CACHED` logs.
- Exact repeat: inspect the `HIT` log; the provider call is skipped.
- Paraphrase: `How do retry delays grow exponentially?` is a different key and produces another miss and insertion.

Show `CostControlMiddleware\ExactResponseCacheExtensions.cs`: lookup first, provider only on miss, store the completed answer. Restart to clear the five-minute cache. Do not use `/stats`.

## Clip 06: semantic response cache — exact-first hybrid

Follow [SemanticResponseCache/README.md](SemanticResponseCache/README.md). Configure the embedding credential through user secrets, then open Scalar at `http://localhost:49485/scalar` or trusted HTTPS.

- Fresh cache: `Explain exponential backoff` produces `EXACT MISS`, `SEMANTIC MISS`, and `ITEM CACHED`.
- Exact repeat: inspect the `EXACT HIT` log; both embedding and chat calls are skipped.
- Candidate paraphrase: `How do retry delays grow exponentially?`. A threshold match returns the original echo; inspect the actual score and `THRESHOLD MATCH` rather than promising a result.
- Unsafe counterexample: after a restart, send `I am from Tokyo`, then `I am from Osaka`. A threshold match can return Tokyo, proving that similarity is not answer equivalence.

Use one sequential caller and wait for each response; the hybrid cache's list is not synchronized. Both samples use `ChatClientBuilder.Use` middleware in `CostControlMiddleware`. The hybrid keeps a single list containing prompts, embeddings, answer text, and expiry; do not add another exact cache around it. Semantic lookup still incurs embedding work. A threshold match does not insert an exact alias or extend the original expiry. There is no `/stats` endpoint.

## Clip 08: conversation context reduction — real provider

Follow [ChatContextReduction/README.md](ChatContextReduction/README.md). Configure chat credentials and open Scalar at `http://localhost:49321/scalar` or trusted HTTPS.

- Send the six documented turns as `{"message":"..."}` in each mode. Three explicit lists in `Program.cs` retain the histories; there is no conversation ID or session store. Requests reuse `ChatDomain.ChatRequest`.
- With one assistant message per turn, trimming starts on turn four (seven pending messages) and summarization on turn six (eleven exceeds six plus four).
- Inspect the last response's `sentMessages` and counts, not every generated answer. Prefill early turns off-camera when appropriate.
- Sending another message appends to that mode's history. Restart the API before repeating the walkthrough, use one sequential caller, and begin with no other requests.

Full history remains stored. Summaries can be regenerated on later requests, and final-input counts exclude the summarizer's own traffic. All callers share each mode's history; do not claim session isolation, concurrent request handling, a hard token bound, perfect recall, or measured savings. Built-in MEAI reducers remain experimental. Restart before using the optional replay script, and do not use Scalar at the same time.

## Clip 10: retrieved fact selection — real provider

Follow [RagContextControl/README.md](RagContextControl/README.md). Configure chat and embedding credentials, then open Scalar at `http://localhost:49323/scalar` or trusted HTTPS.

- Ingest the three short documented facts, optionally before the recorded comparison.
- Ask a related question, then the candidate unrelated database question. Show the selected facts, scores, and provider prompt.
- At most two facts are selected with the defaults. No-match outcomes depend on the model; an empty-index query is a separate deterministic no-context branch, not evidence of threshold filtering.

Top-K caps fact count, not characters or tokens. The final prompt also contains the question, labels, delimiters, and system instructions. Query embeddings and chat have separate costs. Restart for an empty index; duplicate IDs return HTTP 409 without replacing the original fact or generating another embedding. The nine-fact bulk script is optional off-camera rehearsal only.

## Module reset

Stop the running API and clear only temporary overrides introduced for the take. Restarting clears process-local state. These real-provider projects currently share a user-secrets ID: removing credentials through one project also affects the others. Do not automatically clear shared credentials as part of a demo reset.

## Pre-recording validation

```powershell
dotnet build .\SharedBehavior.Tests\SharedBehavior.Tests.csproj
dotnet .\SharedBehavior.Tests\bin\Debug\net10.0\SharedBehavior.Tests.dll -filterVSTest "FullyQualifiedName~RateLimitingTests|FullyQualifiedName~TokenBudgetEndpointTests|FullyQualifiedName~ResponseCacheTests|FullyQualifiedName~ResponseCacheEndpointTests|FullyQualifiedName~SemanticCacheEndpointTests|FullyQualifiedName~CostControlMiddlewareTests|FullyQualifiedName~ChatContextReductionTests|FullyQualifiedName~ContextReductionEndpointTests|FullyQualifiedName~RagContextControlTests|FullyQualifiedName~RagContextEndpointTests"
```
