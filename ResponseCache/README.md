# Built-in response caching

## Course context

Module 2, Clip 3 / T03: **reuse an answer instead of paying for another chat-provider call.** This project uses the standard `Microsoft.Extensions.AI` `UseDistributedCache()` middleware with Microsoft's process-local `IDistributedCache` implementation.

This sample calls OpenAI so its behavior can be compared directly with `PromptCache`. It caches complete chat responses in the application, unlike OpenAI's provider-side prompt caching, which still calls the provider and generates a response.

## Demonstrate with Scalar

Run from the repository root:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-key>" --project .\ResponseCache\ResponseCache.csproj
dotnet user-secrets set "OpenAI:ModelId" "gpt-4.1-mini" --project .\ResponseCache\ResponseCache.csproj
dotnet run --project .\ResponseCache\ResponseCache.csproj
```

The project shares the same user-secrets ID as `PromptCache`, so both commands configure both projects. Open `http://localhost:59159/scalar`, or `https://localhost:59158/scalar` with a trusted development certificate. Restart first for an empty cache. Each cache miss makes a paid OpenAI call; a hit does not. Use `POST /chat`:

```json
{"message":"Explain exponential backoff"}
```

| Step | Message | Response and logs |
| --- | --- | --- |
| 1. First request | `Explain exponential backoff` | `MISS`, followed by `SAVED` after the response is stored |
| 2. Identical request | Repeat the exact same text | `HIT`; the cached response is returned |
| 3. Different request | `How do retry delays grow exponentially?` | `MISS`, followed by `SAVED` |

The first two calls produce this contrast. Each HTTP request still gets its own number, including cache hits:

```text
---
[HTTP REQUEST #1] Explain exponential backoff
[RESPONSE CACHE] MISS — OpenAI will be called.
[RESPONSE CACHE] SAVED — OpenAI response stored in the distributed cache.
[HTTP RESPONSE #1] [200 OK] ...
---
[HTTP REQUEST #2] Explain exponential backoff
[RESPONSE CACHE] HIT — cached response returned; OpenAI skipped.
[HTTP RESPONSE #2] [200 OK] ...
```

`LoggingDistributedCache` decorates the registered `IDistributedCache` only to make its real reads and completed writes visible during the demo. `UseDistributedCache()` still owns all caching behavior; the endpoint needs no cache logic, and no custom chat middleware is required.

## Read the flow

1. `AddDistributedMemoryCache()` registers Microsoft's in-memory implementation of `IDistributedCache`.
2. `LoggingDistributedCache` adds the three teaching logs without changing cache behavior.
3. `AddChatClient(...).UseDistributedCache()` adds Microsoft's `DistributedCachingChatClient` to the `IChatClient` pipeline.
4. The built-in middleware derives its cache key from the chat messages and `ChatOptions`, serializes the `ChatResponse` as JSON, and returns it on a matching request without calling OpenAI.
5. The endpoint depends on `IChatClient`; it does not perform cache lookup or insertion.

`AddDistributedMemoryCache()` implements the distributed-cache abstraction but stores entries only in this application process. Entries disappear on restart and are not shared with another API replica. A shared implementation such as Redis can replace the backing store without changing the endpoint or `UseDistributedCache()`.

## Deliberate boundaries

- This sample teaches the built-in middleware and storage abstraction; it does not add Redis or production cache infrastructure.
- OpenAI is called on every miss and can incur input and output token charges.
- Cache keys are not guaranteed to remain stable across `Microsoft.Extensions.AI` releases.
- Cached data uses JSON serialization, so provider-specific raw representations and some additional-property types may not round-trip with full fidelity.
- `UseDistributedCache()` does not cache requests with `ChatOptions.ConversationId`, because those conversations may hold provider-side state.

Scalar and Serilog are the whole demonstration: there is no `/stats` endpoint or stress script. Continue with [PromptCache](../PromptCache/README.md) to contrast this application-owned response cache with provider-owned prefix caching.
