# Chat Token Cost Controls

## Course context

Module 2, Clip 5 closes the iterative cost-control story. Earlier clips bounded request count, reused prior answers, reduced conversation history, and selected only relevant external knowledge. This clip caps output and rejects provider-bound chat work that does not fit the remaining weighted token window.

This .NET 10 sample builds on the caching lesson and controls the chat work that still needs to reach the provider through three small `IChatClient` middleware steps:

1. Set a maximum output-token count.
2. Reject calls when the local chat-token budget is exhausted.
3. Revisit exact caching so identical prompts bypass both controls and the provider.

The previous `SemanticPromptCache` sample used a hybrid cache with exact lookup followed by semantic lookup. This sample intentionally uses `UseExactPromptCache` only: semantic lookup would add embedding spend and make the chat-token accounting lesson less deterministic.

The implementations are intentionally simple and observable. They teach the concepts without introducing a production tokenizer, distributed cache, embedding provider, or external chat provider.

## Connection to rate limiting

The earlier `RateLimiting` sample used a fixed window with **one permit per incoming HTTP request**. That protects endpoint capacity, but requests can have very different AI costs: a short prompt and a large prompt both consume one request permit.

`UseTokenBudget` applies the same fixed-window primitive to provider-bound chat work with **weighted permits**:

```text
API rate limiting:  each incoming request acquires 1 permit
Chat-token budget:  each cache miss acquires estimated input + maximum output permits
```

The controls are complementary rather than interchangeable. API rate limiting protects the endpoint from caller traffic. The chat-token budget protects provider quota from variable-cost calls. This sample omits API rate-limiting middleware so learners can observe chat-token exhaustion without an earlier request-count limiter rejecting the demonstration.

## Pipeline

```text
Exact prompt cache
  -> output limit
    -> chat-token budget
      -> fake provider
```

The exact cache is outermost. A hit returns immediately, so it does not configure an output limit, acquire chat-token permits, or call the provider.

## Controls

### Output limit

`UseOutputLimit` sets `ChatOptions.MaxOutputTokens`. `FakeChatClient` honors that option by truncating its echoed response and setting the finish reason to `Length`.

### Chat-token budget

`UseTokenBudget` estimates each request as:

```text
input characters / 4 + MaxOutputTokens
```

It acquires that number of permits from a fixed-window limiter. When insufficient permits remain, it returns `429 Too Many Requests` without calling the chat provider. This budget covers estimated chat input and maximum output tokens only; it does not account for embeddings or other model calls.

### Exact prompt cache

`UseExactPromptCache` keeps successful complete responses in memory for `CacheDuration`. Repeating exactly the same messages produces a cache hit and does not increase the provider's `TotalCalls` counter or consume another chat-token permit.

The cache is intentionally process-local and exact-match only. Semantic matching was taught in the previous project and is omitted here so unique prompts have predictable budget cost.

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

`QueueLimit` is zero so exhausted chat-token budgets fail immediately and remain visible during the lesson.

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
2. The exact-cache behavior from the previous lesson being revisited while provider `TotalCalls` increases only once.
3. Unique prompts consuming the local chat-token window until a request receives `429` before reaching the provider.

Use `GET /stats` to compare HTTP activity with actual fake-provider calls.

## Teaching boundaries

- Token counts use a `characters / 4` estimate rather than the provider's tokenizer.
- Permits are reserved from the configured maximum output, not reconciled against actual response usage.
- The fixed-window limiter and exact cache are process-local, so multiple API instances would not share state.
- Embedding usage is outside this sample's budget because semantic lookup is intentionally absent.
