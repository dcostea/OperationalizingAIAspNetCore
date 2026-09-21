# RAG Context Control

## Course context

Module 2, Clip 5 (T03): select **external facts** instead of sending the whole knowledge base. This is input selection, not a hard token budget.

The API ranks in-memory fact embeddings by cosine similarity, filters with `MinimumSimilarity`, and keeps at most `TopK`. Inspect `retrievedFacts`, `providerPrompt`, and `[HTTP REQUEST #n]`/`[HTTP RESPONSE #n]` Serilog logs. Numbers count chat handler entries, including failures, not ingestion. Requests are logged before retrieval; response logs follow successful chat calls. Restart resets numbering.

## Setup

Configure `OpenAI:ApiKey`, `OpenAI:ModelId`, and `OpenAI:EmbeddingModelId` with project user secrets. Embeddings and chat use **real OpenAI calls**, not `FakeChatClient`. Offline tests substitute deterministic clients and vectors. Keep credentials out of source and requests.

From the repository root, run `dotnet run --project .\RagContextControl\RagContextControl.csproj`. Open Scalar at `https://localhost:49322/scalar` with a trusted development certificate, or `http://localhost:49323/scalar`. Restart before the demonstration for an empty index.

## Main demonstration: Scalar

### 1. Add three small facts

Use `POST /ingest` with `id` and `text`, for example `{"id":"retries","text":"Retries should target transient failures and use exponential backoff rather than retrying every error."}`.

| id | text |
| --- | --- |
| `retries` | Retries should target transient failures and use exponential backoff rather than retrying every error. |
| `timeouts` | Each AI provider attempt needs a timeout so slow calls do not consume server resources indefinitely. |
| `weather` | The sample weather station reports sunny conditions and a temperature of 24 degrees Celsius. |

A new ID generates one embedding and returns **201** with `id`, `text`, and `totalFactCount`. An existing or in-progress ID returns **409**: no new embedding and no replacement, even if the text differs. Failed or canceled embedding calls release the ID for retry. IDs are case-sensitive; restart to clear the index. Blank IDs or text return **400**. `[INGEST]` logs show success or duplicates.

### 2. Inspect selected input, not just the generated answer

Send `{"message":"How should retries handle transient failures?"}` to `POST /chat`. Inspect `retrievedFacts`, scores, `retrievedFactCount`, and `providerPrompt`. Defaults select at most two of the three facts; `[RAG #n] SELECTED` shows selected/total counts and context characters before calling chat.

Then ask `Which database engine supports spatial indexes?`. If nothing meets the threshold, the list is empty and the prompt says `No relevant facts were retrieved.` **Chat still runs**; its instructions ask it to acknowledge missing knowledge. Wording is not guaranteed.

Matches depend on the real embedding model. Rehearse without changing the threshold just to force a result. For guaranteed no context, restart and query an empty index; distinguish that from threshold filtering.

## Defaults and boundaries

`RagOptions` remains `TopK = 2` and `MinimumSimilarity = 0.78`. The threshold is inclusive; qualifying facts are ordered by descending score, with source ID as a deterministic tie-breaker.

- **TopK limits fact count, not tokens.** Large facts can still create large prompts.
- `retrievedContextCharacters` measures the facts section, including source labels or the no-context placeholder. `providerPrompt` also includes the question and delimiters; separate system instructions are sent too.
- Scores are not relevance probabilities or correctness guarantees. Evaluate thresholds for the corpus and model.
- Nonempty-index queries generate an embedding even with no matches. Empty-index queries skip embedding. Both still call chat.
- Embeddings and generation have separate costs. Fewer selected facts do not prove total token savings or faster responses.

## MEAI and teaching scope

`IEmbeddingGenerator<string, Embedding<float>>` handles embeddings; `IChatClient` handles answers. Chunking, persistence, vector stores, identity filtering, and hybrid search are outside this lesson.

Grounding instructions are not a complete prompt-injection defense. Returned fact and prompt details are for synthetic demo data, not production exposure.

For optional off-camera rehearsal, restart and run `.\RagContextControl\demo.ps1` from the repository root. It ingests nine fixed IDs and asks four questions over local HTTP with 60-second request timeouts. Rerunning stops at the first duplicate (409). Calls incur real cost; script numbers count its attempted chats only, not ingestion. A failed request stops the replay. Use Scalar for the main demo.
