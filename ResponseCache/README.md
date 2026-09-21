# Exact response caching

## Course context

Module 2, Clip 3 / T03: **reuse an answer instead of paying for another chat-provider call.** This project teaches only exact response caching, using chat-client middleware and a process-local `IMemoryCache`.

The fake provider echoes the prompt. No credentials, embeddings, or network calls to an AI provider are required. This caches complete answer text, not OpenAI's provider-side prompt processing, which still generates a response.

## Demonstrate with Scalar

Run from the repository root:

```powershell
dotnet run --project .\ResponseCache\ResponseCache.csproj
```

Open `http://localhost:59159/scalar`, or `https://localhost:59158/scalar` with a trusted development certificate. Restart first for an empty cache. Use `POST /chat`:

```json
{"message":"Explain exponential backoff"}
```

| Step | Message | Response and logs |
| --- | --- | --- |
| 1. Cache miss | `Explain exponential backoff` | `MISS`, then `ITEM CACHED` in the console |
| 2. Cache hit | Repeat the exact same text | `HIT` in the console; no provider call |
| 3. Different prompt | `How do retry delays grow exponentially?` | `MISS`, then `ITEM CACHED` in the console |

The first two calls produce these middleware logs between `[HTTP REQUEST #n]` and `[HTTP RESPONSE #n]`. Each HTTP request still gets its own number, including cache hits. Here the chat client is fake, so avoided calls demonstrate reuse, not measured provider savings:

```text
[RESPONSE CACHE] MISS — calling chat client.
[RESPONSE CACHE] ITEM CACHED — expires in 00:05:00.
[RESPONSE CACHE] HIT — chat skipped.
```

Scalar and these Serilog logs are the whole demonstration: no `/stats` endpoint or stress script is needed. Complete the calls before the five-minute expiry. Optionally shorten `CacheOptions:CacheDuration`, restart, and repeat after expiry to see another miss and insertion.

## Read the flow

1. `Program.cs` registers `AddMemoryCache` and the `AddChatClient` pipeline once. The endpoint depends only on `IChatClient`.
2. `CostControlMiddleware\ExactResponseCacheExtensions.cs` attaches a `ChatClientBuilder.Use` delegate. It checks memory before invoking the inner chat client.
3. A hit returns the stored answer. A miss calls the provider and stores a nonblank, completed answer.

Matching is case-sensitive and whitespace-sensitive: there is no normalization or similarity calculation. Expiration is absolute, measured from insertion; hits do not extend it. Restarting clears the cache.

## Deliberate boundaries

This lesson assumes exactly what its endpoint sends: one user text prompt and fixed provider settings. The prompt text is the cache key. Failed, cancelled, incomplete, filtered, and blank responses are not stored. Cached answers do not repeat the original call's token usage as new provider work.

The endpoint uses non-streaming calls. With `getStreamingResponseFunc: null`, the builder implements streaming through the non-streaming delegate, not by forwarding to provider streaming.

The cache is intentionally process-local and disappears when the application restarts. Production cache design is outside this lesson.

## Next: an exact-first hybrid cache

The [SemanticResponseCache](../SemanticResponseCache/README.md) lesson extends this flow: **exact lookup → semantic lookup → chat provider**. Both samples use builder middleware from `CostControlMiddleware` and demonstrate behavior through Scalar and Serilog. Exact hits in the hybrid cache skip both embedding and chat work. Semantic hits still need an embedding and a similarity comparison. Keep those additional concerns out of this first demonstration.
