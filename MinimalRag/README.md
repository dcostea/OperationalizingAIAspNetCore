# RAG Context Control

## Course context

Module 2, Clip 3 treats retrieval-augmented generation as an operational context-control technique. The lesson is not a general introduction to RAG. It asks one cost and performance question: **how can an API add relevant external knowledge without sending the entire knowledge base to the model?**

The API:

1. Starts with an empty, process-local knowledge index.
2. Embeds each fact submitted to `POST /ingest` and stores its vector in memory.
3. Embeds each incoming question.
4. Ranks facts with cosine similarity.
5. Keeps at most `TopK` facts above `MinimumSimilarity`.
6. Sends only those facts to `IChatClient`.

The endpoint returns the retrieved facts, scores, selected context size, and exact provider prompt so the context bound is observable.

## Connection to earlier clips

- `RateLimiting` bounded incoming request count.
- `SemanticPromptCache` avoided repeated provider work.
- `ChatContextReduction` bounded conversation history sent with each turn.
- `RagContextControl` now bounds external knowledge added to that context.

Conversation reduction and retrieval solve complementary problems: reduction removes unnecessary prior messages, while retrieval selects only the external facts needed for the current question. The next `TokenBudgetControl` clip enforces a final weighted budget over provider-bound chat work.

## Run

The filesystem path remains `MinimalRag` so existing scripts and project references remain stable, while the project and assembly identity shown by tooling is `RagContextControl`.

The project uses real OpenAI models for both embeddings and chat. Configure user secrets before running:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project MinimalRag/RagContextControl.csproj
dotnet user-secrets set "OpenAI:ModelId" "<chat-model-id>" --project MinimalRag/RagContextControl.csproj
dotnet user-secrets set "OpenAI:EmbeddingModelId" "<embedding-model-id>" --project MinimalRag/RagContextControl.csproj
```

```powershell
dotnet run --project MinimalRag/RagContextControl.csproj
```

The API listens on `https://localhost:49322` and opens Scalar at `/scalar`.

Ingest one fact:

```http
POST https://localhost:49322/ingest
Content-Type: application/json

{
  "id": "cluj-weather",
  "text": "The weather station in Cluj reports rain and a temperature of 12 degrees Celsius."
}
```

Each request embeds and stores one fact. Submitting the same `id` again replaces its text and embedding without increasing the fact count.

In another terminal:

```powershell
./MinimalRag/demo.ps1
```

The script ingests nine sample facts one at a time, then asks questions about retries, token cost, weather, and an unrelated database topic. Relevant questions retrieve one or two bounded facts; an unrelated question retrieves none.

## Configuration

```json
"RagOptions": {
  "TopK": 2,
  "MinimumSimilarity": 0.78
}
```

`TopK` places a hard bound on the number of facts sent to the provider. `MinimumSimilarity` prevents unrelated context from being injected merely because it was the best available match. Together they bound context growth while allowing an explicit no-context result.

Real embedding models produce cosine similarity scores in a narrower, model-specific range than the earlier keyword vectors. With the demo questions, related facts scored roughly 0.80–0.91 while unrelated facts scored roughly 0.70–0.74, so 0.78 separates them. Retune empirically if the corpus, questions, or embedding model change.

## Real provider costs

Both embeddings and chat now call the OpenAI API:

- Every ingestion request incurs one embedding call before the fact is stored.
- Every question incurs one embedding call even when no facts qualify, plus one chat call. These costs must be measured separately.
- A question against an empty index skips query embedding but still reaches the chat model with explicit no-context grounding.

## Teaching implementation

Retrieval depends only on the `IEmbeddingGenerator<string, Embedding<float>>` abstraction, so the embedding provider can be swapped without changing ingestion, similarity, thresholds, or prompt grounding. This endpoint ingests individual facts and intentionally avoids document upload, chunking, background ingestion, and vector-database selection. Real systems should choose those components according to scale, persistence, filtering, availability, latency, and cost requirements.

## What to observe

- The index starts empty; the demo adds nine facts through nine separate ingestion requests.
- Retrieval is separate from generation and depends on the `IEmbeddingGenerator` abstraction.
- Top-K and score thresholds provide explicit context and cost bounds.
- An unrelated query produces an explicit no-context prompt instead of injecting arbitrary facts.
- The fact index and embeddings are process-local and lost on restart.
- Retrieval adds real embedding latency and provider cost even when no facts qualify; those costs must be measured separately from chat generation.
