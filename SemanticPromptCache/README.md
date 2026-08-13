# Hybrid Prompt Cache: Exact Then Semantic

## Course context

Module 2, Clip 2 moves beyond request count and asks whether admitted requests need new provider work. It introduces exact reuse first, then semantic reuse for eligible paraphrases.

This .NET 10 sample teaches prompt reuse in two steps. It starts with an **exact lookup** for identical requests, then adds a **semantic lookup** so eligible paraphrases can reuse an earlier answer.

Real users rephrase: "Explain exponential backoff" and "How do retry delays grow exponentially?" can reuse the same answer. Embeddings and cosine similarity identify that proximity, while a conservative anchor check prevents obvious collisions between different names, numbers, and time qualifiers.

## Connection to rate limiting

The earlier `RateLimiting` sample limits incoming HTTP request volume. It acquires one permit for every request before the protected endpoint runs, regardless of whether that request would repeat earlier work.

This sample addresses the next cost question: **after a request is admitted, can provider work be avoided?** Exact and semantic cache hits still represent incoming HTTP requests, but they avoid another chat-provider call. Rate limiting protects API capacity; prompt caching reduces repeated downstream work.

## Learning progression

1. Send a new prompt: both lookups miss and the chat provider runs.
2. Repeat it exactly: exact lookup returns before embedding generation.
3. Rephrase it: exact lookup misses, semantic lookup generates an embedding, and a compatible match can avoid the chat provider.
4. Change an answer-sensitive name, number, or time qualifier: the anchor check forces a miss even when cosine similarity is high.

## Runtime pipeline

```text
Exact lookup
  -> semantic lookup (anchor check + embedding cosine similarity)
	-> fake provider
```

Both lookups are part of `UseHybridPromptCache` and share one process-local cache. The extension accepts the embedding generator, similarity threshold, cache duration, and logger while `SemanticCacheOptions` remains owned by this application. Do not compose it with `UseExactPromptCache`: that would add a redundant second exact-cache layer.

Cosine similarity measures semantic proximity, not answer equivalence. At the default threshold, `What is the stock price for Microsoft?` scored `0.923` against the cached Nvidia question, and `weather tomorrow` scored `0.935` against a generic weather question. Raising the threshold would also reject useful paraphrases such as the exponential-backoff pair (`0.905`). The sample therefore requires matching answer-sensitive anchors before considering similarity:

- temporal words such as `today`, `tomorrow`, and `latest`;
- numbers;
- non-leading capitalized names such as `Microsoft` and `Nvidia`.

This is a teaching guard, not a general entity-recognition solution.

## Why real embeddings but a fake chat client

- **Embeddings are real OpenAI** because semantic similarity is the measured behavior. Exact hits do not generate embeddings; only new prompt text reaches this stage.
- **The chat provider stays fake** because its output is only the observation instrument. The echo makes a semantic hit unmistakable — the response echoes the ORIGINAL prompt, not your paraphrase — and `GET /stats` shows provider `TotalCalls` lagging behind HTTP requests, proving which calls were avoided.

## Setup

Configure the OpenAI credentials with user secrets (only the embedding model is used):

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "sk-..." --project SemanticPromptCache
```

The embedding model defaults to `text-embedding-3-small` in `appsettings.json`.

## Run the lesson

Start the API and open Scalar:

```powershell
dotnet run --project SemanticPromptCache
```

1. **Miss** — send `Explain exponential backoff` to `POST /chat`.
2. **Exact hit** — repeat it. The log reports `EXACT HIT`; neither an embedding nor a chat-provider call is generated.
3. **Semantic hit** — send `How do retry delays grow exponentially?`. The answer echoes the original prompt and the provider call count does not increase.
4. **Protected entity miss** — send `What is the stock price for Nvidia?`, then `What is the stock price for Microsoft?`. Their high similarity is ignored because the proper-name anchors differ.
5. **Protected temporal miss** — send `What is the weather today?`, then `What is the weather tomorrow?`. Their temporal anchors differ, so both reach the provider.
6. Call `GET /stats` after each step and compare provider `TotalCalls` with the number of HTTP requests.

## Configuration

```json
"SemanticCacheOptions": {
  "SimilarityThreshold": 0.9,
  "CacheDuration": "00:05:00"
}
```

## Teaching boundaries

- The semantic cache is process-local with a linear scan — no vector store, no eviction beyond time-based expiry.
- Every exact miss costs an embedding call before semantic comparison; semantic lookup is not free, just far cheaper than a chat completion.
- Threshold tuning alone cannot prevent false hits; embeddings do not prove answer equivalence.
- The anchor heuristic catches the demonstrated entity/time/number collisions but cannot replace domain-aware validation or a model-based equivalence check.

The next `ChatContextReduction` sample addresses requests that still require generation by reducing how much conversation history reaches the provider. `RagContextControl` then bounds external knowledge, and `TokenBudgetControl` closes the module with output limits and a local weighted chat-token budget.
