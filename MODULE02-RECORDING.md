# Module 2 recording runbook

Use PowerShell 7. Start only one project at a time. Commands assume the repository root unless a block changes directory. Fake-provider demos are deterministic and credential-free. Mixed and real-provider demos can incur cost; response text, latency, usage, and similarity scores can vary by model.

## Demo classification

| Clip | Project | Provider mode | Recording use |
| --- | --- | --- | --- |
| 1 | `RateLimiting` | Deterministic fake chat | Preferred deterministic take |
| 2 | `SemanticPromptCache` | Real OpenAI embeddings + fake chat | Mixed; cache behavior is visible, similarity is model-dependent |
| 3 | `ChatContextReduction` | Real OpenAI chat | Real-provider take |
| 4 | `MinimalRag/RagContextControl.csproj` | Real OpenAI embeddings + chat | Real-provider take |
| 5 | `TokenBudgetControl` | Deterministic fake chat | Preferred deterministic take |
| 5 | `TokenUsageAccounting` | Real OpenAI chat | Real-provider accounting take |

## Clip 1: request rate limiting — deterministic fake provider

Start the API:

```powershell
dotnet run --project RateLimiting/RateLimiting.csproj
```

In another terminal:

```powershell
./RateLimiting/stress.ps1
```

The script targets `https://localhost:49480`. Current defaults are a provider limit of 30 requests/minute evaluated over 10 seconds, which permits five provider calls in that window, and an API fixed window of three requests per 10 seconds with no queue.

Expected outcomes:

- `POST /chat/unprotected` reaches the fake provider on every attempt. Calls after the provider's fifth call in the window return provider `429` responses.
- After the script waits 10 seconds, five calls go to `POST /chat/protected`.
- The first three protected requests enter the endpoint. Requests four and five receive API `429` responses before the endpoint and provider run.
- `GET /stats` confirms that API-level rejections do not increase `totalCalls`.

Reset: stop and restart the API to clear fake-provider counters and both fixed windows.

## Clip 2: hybrid prompt cache — mixed provider demo

This sample uses real OpenAI embeddings and deterministic fake chat. Configure only the embedding credential; `text-embedding-3-small` is the current default.

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project SemanticPromptCache/SemanticPromptCache.csproj
dotnet run --project SemanticPromptCache/SemanticPromptCache.csproj
```

In another terminal:

```powershell
$baseUrl = "https://localhost:49484"
function Send-CachePrompt([string]$message) {
  $body = @{ message = $message } | ConvertTo-Json
  Invoke-RestMethod "$baseUrl/chat" -Method Post -ContentType "application/json" -Body $body -SkipCertificateCheck
}

Send-CachePrompt "Explain exponential backoff"
Invoke-RestMethod "$baseUrl/stats" -SkipCertificateCheck
Send-CachePrompt "Explain exponential backoff"
Invoke-RestMethod "$baseUrl/stats" -SkipCertificateCheck
Send-CachePrompt "How do retry delays grow exponentially?"
Invoke-RestMethod "$baseUrl/stats" -SkipCertificateCheck
```

Expected outcomes:

- First call: `cache_kind` is `miss`; the fake chat provider echoes the original prompt; `totalCalls` becomes 1.
- Exact repeat: `cache_kind` is `exact`; neither embedding generation nor fake chat runs; `totalCalls` remains 1.
- Paraphrase: with the documented model and current `0.9` threshold, this is intended to be a `semantic` hit and return the cached original echo while `totalCalls` remains 1. Similarity is a real-provider measurement, so verify it in rehearsal rather than promising an exact score.

Optional anchor-defense calls:

```powershell
Send-CachePrompt "What is the stock price for Nvidia?"
Send-CachePrompt "What is the stock price for Microsoft?"
```

Both should be misses because answer-sensitive proper-name anchors differ, even if embedding similarity is high.

Reset: stop and restart the API to clear the five-minute process-local cache and fake-provider counters. Remove secrets when the recording environment must be cleaned:

```powershell
dotnet user-secrets remove "OpenAI:ApiKey" --project SemanticPromptCache/SemanticPromptCache.csproj
```

## Clip 3: conversation context reduction — real provider

Configure OpenAI chat credentials:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project ChatContextReduction/ChatContextReduction.csproj
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>" --project ChatContextReduction/ChatContextReduction.csproj
dotnet run --project ChatContextReduction/ChatContextReduction.csproj
```

In another terminal:

```powershell
./ChatContextReduction/demo.ps1
```

The script targets `https://localhost:49320` and sends eight turns to each of `POST /chat/unreduced`, `POST /chat/trimmed`, and `POST /chat/summarized`. Current defaults retain six recent messages and trigger summarization after the history exceeds that target by four messages.

Expected outcomes:

- Every response contains `answer`, `storedMessageCount`, `sentMessageCount`, `estimatedStoredCharacters`, and `estimatedSentCharacters`.
- Unreduced context grows with the complete conversation.
- Trimmed context remains bounded to recent messages after reduction begins.
- Summarized context compacts older turns and can make an additional real model call when its threshold is crossed.
- Exact answer wording and whether every detail is recalled are model-dependent; record the counts and logs as the stable evidence.

Reset one history:

```powershell
Invoke-RestMethod "https://localhost:49320/chat/trimmed/demo-trimmed" -Method Delete -SkipCertificateCheck
```

Restart the API to clear all process-local histories. Optional credential cleanup:

```powershell
dotnet user-secrets remove "OpenAI:ApiKey" --project ChatContextReduction/ChatContextReduction.csproj
dotnet user-secrets remove "OpenAI:ModelId" --project ChatContextReduction/ChatContextReduction.csproj
```

## Clip 4: bounded RAG context — real provider

This demo makes real embedding calls for ingestion and questions, plus real chat calls for answers.

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project MinimalRag/RagContextControl.csproj
dotnet user-secrets set "OpenAI:ModelId" "<chat-model-id>" --project MinimalRag/RagContextControl.csproj
dotnet user-secrets set "OpenAI:EmbeddingModelId" "<embedding-model-id>" --project MinimalRag/RagContextControl.csproj
dotnet run --project MinimalRag/RagContextControl.csproj
```

In another terminal:

```powershell
./MinimalRag/demo.ps1
```

The script targets `https://localhost:49322`, ingests nine facts through `POST /ingest`, then calls `POST /chat`. Current retrieval defaults are `TopK = 2` and `MinimumSimilarity = 0.78`.

Expected outcomes:

- Each ingestion returns HTTP `201` with `id`, `text`, and increasing `totalFactCount` up to 9.
- Every chat response exposes `retrievedFactCount`, `totalFactCount`, `retrievedContextCharacters`, `retrievedFacts`, and `providerPrompt`.
- No response can include more than two retrieved facts.
- Related questions should retrieve relevant facts; the unrelated database question is intended to retrieve none. Scores and borderline matches depend on the embedding model, so rehearse after changing models.
- The model answer is variable; the returned retrieval metadata is the stable operational evidence.

Reset: stop and restart the API to clear the process-local fact index. Optional credential cleanup:

```powershell
dotnet user-secrets remove "OpenAI:ApiKey" --project MinimalRag/RagContextControl.csproj
dotnet user-secrets remove "OpenAI:ModelId" --project MinimalRag/RagContextControl.csproj
dotnet user-secrets remove "OpenAI:EmbeddingModelId" --project MinimalRag/RagContextControl.csproj
```

## Clip 5: local token controls — deterministic fake provider

```powershell
dotnet run --project TokenBudgetControl/TokenBudgetControl.csproj
```

In another terminal:

```powershell
./TokenBudgetControl/stress.ps1
```

The script targets `https://localhost:49482`. Current defaults are 30 weighted token permits per 20 seconds, a five-token output limit, no queue, and a one-minute exact-cache lifetime.

Expected outcomes:

- The long first prompt returns `200`; `answer` is capped at 20 characters and `finish_reason` is `Length`.
- The repeated exact prompt calls the fake provider only once; the second response is a cache hit and does not consume another budget permit.
- After a fresh 20-second window, unique prompts consume weighted permits until a request receives local `429` without increasing provider `totalCalls`.

Reset: stop and restart the API to clear the exact cache, token window, and provider counters.

## Clip 5: estimated versus actual usage — real provider

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project TokenUsageAccounting/TokenUsageAccounting.csproj
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>" --project TokenUsageAccounting/TokenUsageAccounting.csproj
dotnet run --project TokenUsageAccounting/TokenUsageAccounting.csproj
```

In another terminal:

```powershell
$baseUrl = "https://localhost:49486"
$prompts = @(
  "Explain retries.",
  "Explain retries with exponential backoff, jitter, and a maximum attempt count.",
  "¿Por qué una API de IA debe medir tokens, latencia y errores?"
)

foreach ($prompt in $prompts) {
  $body = @{ message = $prompt } | ConvertTo-Json
  Invoke-RestMethod "$baseUrl/chat" -Method Post -ContentType "application/json" -Body $body -SkipCertificateCheck
}
Invoke-RestMethod "$baseUrl/usage" -SkipCertificateCheck | Format-List
```

Expected outcomes:

- Each successful `POST /chat` response contains `answer`, `finish_reason`, and `usage.input_tokens`, `usage.output_tokens`, and `usage.total_tokens` when the provider supplies usage.
- `GET /usage` shows three accounted calls and cumulative estimated-versus-actual totals.
- Exact token counts and estimate error are provider/model-dependent; do not script fixed numbers.

Reset: restart the API to clear process-local usage totals. Optional credential cleanup:

```powershell
dotnet user-secrets remove "OpenAI:ApiKey" --project TokenUsageAccounting/TokenUsageAccounting.csproj
dotnet user-secrets remove "OpenAI:ModelId" --project TokenUsageAccounting/TokenUsageAccounting.csproj
```

## Module reset

Stop the running API. Clear temporary environment overrides if any were used:

```powershell
Remove-Item Env:FakeChatClientOptions__Scenario -ErrorAction SilentlyContinue
Remove-Item Env:FakeChatClientOptions__Randomness -ErrorAction SilentlyContinue
```

Restarting each sample clears its process-local counters, caches, windows, histories, indexes, and usage totals.

## Pre-recording validation

```powershell
dotnet build OperationalizingAIAspNetCore.slnx
dotnet test SharedBehavior.Tests/SharedBehavior.Tests.csproj
```
