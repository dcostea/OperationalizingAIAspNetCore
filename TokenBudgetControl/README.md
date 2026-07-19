# Token Cost Controls

This .NET 10 sample treats AI cost as a design constraint through three small `IChatClient` middleware steps:

1. Set a maximum output-token count.
2. Reject calls when the local token budget is exhausted.
3. Cache exact repeated prompts so they do not call the provider again.

The implementations are intentionally simple and observable. They teach the concepts without introducing a production tokenizer, distributed cache, or external AI provider.

## Pipeline

```text
Prompt cache
  -> output limit
    -> token budget
      -> fake provider
```

The cache is outermost. A cache hit returns immediately, so it does not acquire token-budget permits or call the provider.

## Controls

### Output limit

`UseOutputLimit` sets `ChatOptions.MaxOutputTokens`. `FakeChatClient` honors that option by truncating its echoed response and setting the finish reason to `Length`.

### Token budget

`UseTokenBudget` estimates each request as:

```text
input characters / 4 + MaxOutputTokens
```

It acquires that number of permits from a fixed-window limiter. When insufficient permits remain, it returns `429 Too Many Requests` without calling the provider.

### Prompt cache

`UsePromptCache` keeps successful complete responses in memory for `CacheDuration`. Repeating exactly the same messages produces a cache hit and does not increase the provider's `TotalCalls` counter.

The cache is intentionally process-local and exact-match only. It does not demonstrate distributed, semantic, or production cache management.

## Configuration

```json
"TokenBudgetOptions": {
  "TokensPerWindow": 30,
  "Window": "00:00:20",
  "MaxOutputTokens": 5,
  "QueueLimit": 0,
  "CacheDuration": "00:01:00"
}
```

`QueueLimit` is zero so exhausted budgets fail immediately and remain visible during the lesson.

## Run the lesson

Start the API:

```powershell
dotnet run --project TokenBudgetControl
```

In another terminal:

```powershell
./TokenBudgetControl/stress.ps1
```

The script demonstrates:

1. A response being capped by the maximum output-token setting.
2. The same prompt sent twice while provider `TotalCalls` increases only once.
3. Unique prompts consuming the local window budget until a request receives `429` before reaching the provider.

Use `GET /stats` to compare HTTP activity with actual fake-provider calls.
