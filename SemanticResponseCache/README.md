# Semantic response caching — exact first

## Course context

Module 2, Clip 3 / T03: **reuse an answer instead of paying for another chat-provider call.** Start with [ResponseCache](../ResponseCache/README.md), then extend the same middleware flow into a hybrid cache:

**Exact lookup → embedding and semantic lookup → chat provider on miss.**

Both samples cache complete answer text in process memory. This is not OpenAI's provider-side prompt caching, which reuses input processing while still generating a response. Token budgeting, conversation reduction, and retrieval stay in their own lessons.

## Demonstrate with Scalar

Only embeddings use OpenAI; chat responses are deterministic fake echoes. Embedding calls incur real cost. Configure the key using user secrets, never source code or request bodies. From the repository root:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project .\SemanticResponseCache\SemanticResponseCache.csproj
dotnet run --project .\SemanticResponseCache\SemanticResponseCache.csproj
```

`OpenAI:EmbeddingModelId` defaults to `text-embedding-3-small`. Open `http://localhost:49485/scalar`, or `https://localhost:49484/scalar` with a trusted development certificate. Restart first for an empty cache. Use `POST /chat` with `{"message":"Explain exponential backoff"}`.

| Step | Message | Response and logs |
| --- | --- | --- |
| 1. Miss | `Explain exponential backoff` | `EXACT MISS`, `SEMANTIC MISS`, then `ITEM CACHED` in the console |
| 2. Exact hit | Repeat the exact same text | `EXACT HIT` in the console; neither embedding nor chat work |
| 3. Candidate reuse | `How do retry delays grow exponentially?` | If similarity meets the threshold, the original answer is returned and `THRESHOLD MATCH` reports the similarity; no chat call |

Logs use `[SEMANTIC RESPONSE CACHE]` between `[HTTP REQUEST #n]` and `[HTTP RESPONSE #n]`; hits still get an HTTP request number. `EXACT MISS` announces embedding work; `SEMANTIC MISS` shows the best similarity (`none` for an empty cache), threshold, and a chat call. `ITEM CACHED` shows the expiry duration. `THRESHOLD MATCH` shows similarity >= threshold and skips chat, not the embedding already generated. It is a semantic cache hit, not proof of answer equivalence. Scalar and Serilog are the whole demonstration: no `/stats` endpoint or stress script is needed.

Three safe-use variants to rehearse (restart before each pair):

| Cached prompt | Candidate prompt |
| --- | --- |
| `Explain exponential backoff` | `How do retry delays grow exponentially?` |
| `What is an API rate limit?` | `Explain API request rate limiting` |
| `Why use a circuit breaker?` | `What problem does the circuit breaker pattern solve?` |

Then demonstrate the unsafe counterexample: cache `I am from Tokyo`, followed by `I am from Osaka`. The texts can exceed the threshold even though the city changes the answer. If they match, the second response incorrectly echoes Tokyo: similarity is not answer equivalence. This sample deliberately has no answer-equivalence guard.

**Rehearse each pair.** Real similarity scores depend on the embedding model and input. A miss is a valid outcome; do not promise a match, relabel a miss, or lower the threshold merely to force the recording. Complete each sequence before the five-minute expiry.

## Read the flow

1. `Program.cs` registers the embedding generator, `SemanticCache`, and an `AddChatClient` pipeline.
2. `CostControlMiddleware\SemanticResponseCacheExtensions.cs` receives the injected cache and attaches a `ChatClientBuilder.Use` delegate, just like the exact-cache sample.
3. `SemanticCache` holds prompt, embedding, answer text, and absolute expiry in one process-local list. Exact lookup comes first; entries are then compared using cosine similarity. Do not wrap this hybrid middleware in a second exact cache.
4. Only nonblank answers that finish with `Stop` are stored. Cached text is returned in a fresh response, without reporting the original call's token usage as new provider work.

`SimilarityThreshold` defaults to `0.9`; `CacheDuration` defaults to `00:05:00`. Hits do not extend expiry. Restarting clears state. Expired entries cannot supply exact or semantic hits.

## Deliberate boundaries

- Both cache samples assume one user text message with fixed provider settings. They do not handle varying options, histories, or nontext input as separate cache keys. Failed, cancelled, truncated, filtered, and blank responses are not stored.
- These endpoints use non-streaming calls. With `getStreamingResponseFunc: null`, the builder implements streaming through the non-streaming delegate, not by forwarding to provider streaming.
- Every exact miss generates an embedding, including when the cache is empty. Threshold matches therefore avoid chat work, not all provider work.
- A threshold match does not insert a new exact entry for the paraphrase. Repeating it still requires an embedding and does not restart the original answer's expiry.
- Similarity is not proof that two prompts should share an answer; production reuse needs domain-specific safety rules.
- Use one sequential demo caller and wait for each response. The singleton cache uses an unsynchronized list; concurrent access is not supported. There is no vector database, distributed coordination, tenant isolation, or capacity policy.

The offline tests substitute deterministic embeddings and verify calls, cache behavior, and logs. They do not measure real-model quality or savings. This project shares its user-secrets ID with other real-provider samples; do not clear shared credentials to reset a demo.
