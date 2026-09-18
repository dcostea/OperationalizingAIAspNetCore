# RAG Context Control

## Course context

Module 2, Clip 5 contributes to T03 by selecting external facts instead of sending an entire knowledge base. This is **retrieved input selection**, not a RAG introduction, document-ingestion system, or hard token budget. It complements the separate conversation-reduction lesson without composing the two pipelines.

The API stores fact embeddings locally, ranks them by cosine similarity for each question, filters with `MinimumSimilarity`, and keeps at most `TopK`. The returned fact list and `providerPrompt`, together with existing Serilog logs, make selection visible. No statistics endpoint or script is needed for the main lesson.

## Setup

The folder, project, and assembly are named `RagContextControl`. Configure `OpenAI:ApiKey`, `OpenAI:ModelId`, and `OpenAI:EmbeddingModelId` with user secrets for `RagContextControl\RagContextControl.csproj`. Both embeddings and chat use real OpenAI services and incur cost. Keep credentials out of source and demo requests.

From the repository root, run `dotnet run --project .\RagContextControl\RagContextControl.csproj`. Open Scalar at `https://localhost:49322/scalar` with a trusted development certificate, or `http://localhost:49323/scalar`. Restart before the demonstration for an empty index.

## Main demonstration: Scalar

### 1. Add three small facts

Use `POST /ingest` with `id` and `text`, for example `{"id":"retries","text":"Retries should target transient failures and use exponential backoff rather than retrying every error."}`.

| id | text |
| --- | --- |
| `retries` | Retries should target transient failures and use exponential backoff rather than retrying every error. |
| `timeouts` | Each AI provider attempt needs a timeout so slow calls do not consume server resources indefinitely. |
| `weather` | The sample weather station reports sunny conditions and a temperature of 24 degrees Celsius. |

Each successful ingestion embeds one fact and returns HTTP 201 with its ID/text and `totalFactCount`. Reusing an ID returns HTTP 409 Conflict without embedding again or changing the original text, vector, or count. This also applies while the first ingestion for that ID is in progress. Failed or canceled embedding calls release the ID so ingestion can be retried. IDs are case-sensitive and unique only within this process; restarting clears the index. There is no need to narrate all ingestion output; prepare facts before the query comparison if that keeps the recording shorter.

### 2. Inspect selected input, not just the generated answer

In `POST /chat`, send `{"message":"How should retries handle transient failures?"}`. Inspect `retrievedFacts`, scores, `retrievedFactCount`, and `providerPrompt`. No more than two facts can be selected with the defaults; the entire three-fact index is not sent. The context log shows selected versus total fact count.

Then ask `Which database engine supports spatial indexes?`. If no fact reaches the threshold, the response shows an empty retrieved list and the prompt contains `No relevant facts were retrieved.` The model is instructed to acknowledge missing knowledge, but generated wording is not guaranteed. For a guaranteed **empty-index** branch demonstration, restart and query before ingesting; label this separately from threshold filtering.

Rehearse with the actual embedding model. Scores and matches are model-dependent; an unrelated question is a candidate for no matches, not a fixed assertion. Inspect the evidence rather than altering the threshold merely to force a desired take. No script or counter detour is required.

## Defaults and boundaries

`RagOptions` remains `TopK = 2` and `MinimumSimilarity = 0.78`. The threshold is inclusive; qualifying facts are ordered by descending score, with source ID as a deterministic tie-breaker.

- **Top-K bounds fact count, not characters or tokens.** Two large facts can still produce a very large prompt. The question, source labels, delimiters, and system instructions also contribute input beyond selected fact text.
- `retrievedContextCharacters` measures the constructed facts section, including its no-context placeholder when empty. `providerPrompt` shows the user message; separate system grounding instructions also reach the model.
- Cosine similarity is not a probability of relevance or an answer-correctness guarantee. A threshold should be evaluated for the chosen corpus and model, not copied as a universal value.
- Ingestion generates an embedding only for a new ID; duplicates are rejected before embedding. Queries against a nonempty index generate an embedding even when nothing qualifies. Empty-index queries skip embedding. All these query paths still call the chat model.
- Fewer facts can reduce generation input, but embeddings and generation have separate costs. The sample does not establish total token savings or improved p95 latency.

## MEAI and teaching scope

Keep `IEmbeddingGenerator<string, Embedding<float>>` and `IChatClient` as the existing MEAI boundaries. Document processing, MEAI ingestion extensions, vector-store abstraction, chunking, persistence, filtering by identity, and hybrid search are separate choices—not dependencies needed for three in-memory facts.

Grounding instructions and fact delimiters remain, but this is not a complete prompt-injection defense; the security lessons cover that concern. Prompt/fact details are returned deliberately for synthetic teaching data, not as a recommendation to expose production context.

`.\RagContextControl\demo.ps1` remains optional for off-camera bulk ingestion/rehearsal only. Run it from the repository root. It ingests nine fixed IDs and sends four questions with finite request timeouts over local HTTP. Restart first for an empty index: rerunning against those existing IDs stops on HTTP 409. Every successful rehearsal incurs real embedding and chat calls. Scalar is the primary lesson approach.
