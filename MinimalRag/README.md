# Minimal RAG

## Course context

Module 2, Clip 3 demonstrates retrieval-augmented generation as a context-control technique. Instead of sending an entire knowledge base or unrelated chat history, the API:

1. Embeds a small fact corpus once in memory.
2. Embeds each incoming question.
3. Ranks facts with cosine similarity.
4. Keeps at most `TopK` facts above `MinimumSimilarity`.
5. Sends only those facts to `IChatClient`.

The endpoint returns the retrieved facts, scores, selected context size, and exact provider prompt so every step is observable.

## Run

```powershell
dotnet run --project MinimalRag
```

The API listens on `https://localhost:49322` and opens Scalar at `/scalar`.

In another terminal:

```powershell
./MinimalRag/demo.ps1
```

The script asks questions about retries, token cost, weather, and an unrelated database topic. Relevant questions retrieve one or two facts; an unrelated question retrieves none.

## Configuration

```json
"RagOptions": {
  "TopK": 2,
  "MinimumSimilarity": 0.25
}
```

`TopK` bounds the number of facts sent to the provider. `MinimumSimilarity` prevents an unrelated fact from being injected merely because it was the best available match.

## Why the chat response echoes the prompt

The project uses the shared `FakeChatClient`, which echoes its input. This intentionally exposes the exact grounded prompt and keeps the retrieval lesson deterministic, offline, and free of provider cost. Replace it with any `IChatClient` implementation to generate a natural-language answer without changing retrieval.

## In-memory embedding generator

`InMemoryEmbeddingGenerator` implements `IEmbeddingGenerator<string, Embedding<float>>` with ten fixed semantic keyword dimensions. It is suitable for demonstrating abstraction, indexing, similarity, thresholds, and prompt grounding.

It is not a production embedding model. Real systems should use a trained embedding model and a vector store appropriate for their scale, persistence, filtering, and availability requirements.

## What to observe

- The corpus contains nine facts, but only qualifying facts reach the provider.
- Retrieval is separate from generation and depends on the `IEmbeddingGenerator` abstraction.
- Top-K and score thresholds provide explicit context and cost bounds.
- An unrelated query produces an explicit no-context prompt instead of injecting arbitrary facts.
- The fact index and embeddings are process-local and rebuilt on restart.
