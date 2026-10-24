# Provider prompt caching

Module 2, Clip 3 / T03: **observe OpenAI reusing a stable input prefix while still generating a new answer.** This is a real, paid-provider demonstration. It does not store or reuse complete responses in the application.

## Configure and run

The project uses the same user-secrets ID as `ResponseCache`. Configure the OpenAI API key and model:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-key>" --project .\PromptCache\PromptCache.csproj
dotnet user-secrets set "OpenAI:ModelId" "gpt-4.1-mini" --project .\PromptCache\PromptCache.csproj
dotnet run --project .\PromptCache\PromptCache.csproj
```

Because the projects share a user-secrets ID, these settings apply to both caching samples.

Open `http://localhost:59163/scalar`, or `https://localhost:59162/scalar` with a trusted development certificate. Each request makes a real OpenAI call and can incur input and output token charges.

## Scalar demonstration

`SystemPrompt.md` supplies the same long course reference first and `Program.cs` places the changing question last. The reference is designed to exceed OpenAI's 1,024-token minimum for prompt caching. Send these requests close together:

1. `Why can retries increase cost?`
2. `What does a circuit breaker do?`
3. `How is prompt caching different from response caching?`

The first request is cold, the second repeats it, and the remaining requests change only the final question. OpenAI is called for every request. Inspect `cached_input_tokens` in each HTTP response and this console evidence:

```text
---
[HTTP REQUEST #2] What does a timeout bound?
[PROMPT CACHE] HIT — provider called; input 1742, cached input 1664, output 63, total 1805 tokens.
[HTTP RESPONSE #2] [200 OK] ...
```

The first eligible request populates the provider-managed cache, so a later request is the one expected to report cached tokens. The exact counts vary. A positive cached-input count is the evidence of reuse. `NO CACHED TOKENS` means the provider reported zero cached input tokens or did not provide that usage detail; it is not converted into a success claim. Lower latency alone does not prove a hit.

Restarting this application does not clear OpenAI's provider-managed cache, so the first request in a recording may already report `HIT`. Send the requests close together, but do not promise a `NO CACHED TOKENS` then `HIT` sequence.

## What “prefix” means

The prefix is the identical content at the beginning of the complete model input. Here it is the checked-in `SystemPrompt.md` file. The user question comes afterward and can change without changing that beginning:

```text
[same system prompt][different final question]
```

Put stable instructions, reference documents, and tool definitions first. Put changing per-request content last. Changing text near the beginning can prevent reuse of everything after that point.

## Boundaries

- Prompt caching is provider- and model-specific. OpenAI currently requires at least 1,024 input tokens, while eligibility, retention, and pricing can change.
- Supported OpenAI models manage prompt caching automatically; the application does not insert or retrieve cache entries.
- A hit still invokes OpenAI and still generates and charges for output tokens.
- Hits are not guaranteed, even for eligible matching input. Provider usage metadata is authoritative.
- This project intentionally has no fake-provider mode because a fake cannot demonstrate provider prompt caching. Offline integration tests substitute `IChatClient` only to verify message ordering and usage interpretation.

Compare this with [ResponseCache](../ResponseCache/README.md), where an application cache hit returns an existing response and skips the provider entirely.
