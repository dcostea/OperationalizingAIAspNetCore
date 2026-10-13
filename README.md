# Operationalizing AI-powered ASP.NET Core 10 Web APIs

Teaching samples for the Pluralsight course **Operationalizing AI-powered ASP.NET Core 10 Web APIs**. The projects progress from an unprotected AI endpoint through resilience, cost control, streaming, security, provider abstraction, and observability.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- PowerShell 7 for the included `.ps1` demonstrations
- A trusted ASP.NET Core development certificate for HTTPS samples: `dotnet dev-certs https --trust`
- Provider-specific prerequisites only for the real-provider samples described below

## Build and test

Run these commands from the repository root:

```powershell
dotnet restore OperationalizingAIAspNetCore.slnx
dotnet build OperationalizingAIAspNetCore.slnx --no-restore
dotnet test --project .\SharedBehavior.Tests\SharedBehavior.Tests.csproj --no-build
dotnet test --project .\AIBehaviorEvaluations\AIBehaviorEvaluations.csproj --no-build --filter-trait "EvaluationMode=Deterministic"
```

`global.json` selects the .NET 10 Microsoft.Testing.Platform runner for both xUnit v3 test projects. Use `--project` and `--filter-trait`, not the older VSTest command syntax. Live OpenAI evaluations are explicit tests: credentials alone do not enable them. See the [evaluation demo](AIBehaviorEvaluations/README.md) for the deliberate paid opt-in.

Run an individual sample with its project path, for example:

```powershell
dotnet run --project NoResiliency/NoResiliency.csproj
```

Each runnable project's README contains its endpoints, launch port, configuration, and demonstration commands.

## Credentials and deterministic samples

Never commit API keys, model credentials, populated `appsettings.*.json` secrets, or local model artifacts. Store development credentials with [.NET user secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets), targeting the project that consumes them:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<api-key>" --project WebApiBasic/WebApiBasic.csproj
dotnet user-secrets set "OpenAI:ModelId" "<model-id>" --project WebApiBasic/WebApiBasic.csproj
```

User secrets keep values out of the repository but are not an encrypted production secret store. Use an approved managed secret store and workload identity in deployed environments. Avoid putting credentials in command history, logs, screenshots, request payloads, or telemetry.

Projects marked **Fake** need no provider credentials. Most use the shared `FakeChatClient`; the T04 middleware lesson uses a small local fake that deliberately follows a hostile document instruction so the disclosure guard is observable. These make output, failures, and timing repeatable for teaching and tests. **Real** projects call an external or local model and can incur cost; their latency, output, quotas, and errors are not deterministic. **Mixed** projects deliberately combine real embeddings with fake chat. **Configurable** projects select among local and hosted providers at startup.

## Course project map

### Module 1 — Operational foundations and resilient endpoints

| Clip | Project | Provider | Focus |
| --- | --- | --- | --- |
| 1 | [NoResiliency](NoResiliency/README.md) | Fake | Reproducible unprotected endpoint and provider failures |
| 1 | [WebApiBasic](WebApiBasic/README.md) | Real OpenAI | Provider-neutral `IChatClient` endpoint with no resilience middleware |
| 2 | [ResiliencyTimeout](ResiliencyTimeout/README.md) | Fake | Per-attempt timeout and caller-cancellation distinction |
| 2 | [ResiliencyTimeoutRetry](ResiliencyTimeoutRetry/README.md) | Fake | Bounded retry around per-attempt timeout |
| 2 | [ResiliencyTimeoutRetryCircuitBreaker](ResiliencyTimeoutRetryCircuitBreaker/README.md) | Fake | Shared circuit state and fail-fast behavior |
| 3 | [ResiliencyTimeoutRetryCircuitBreakerFallback](ResiliencyTimeoutRetryCircuitBreakerFallback/README.md) | Fake | Cached, secondary-provider, and static fallback tiers |

The deterministic recording sequence is in [MODULE01-RECORDING.md](MODULE01-RECORDING.md).

### Module 2 — Cost and context control

| Clip | Project | Provider | Focus |
| --- | --- | --- | --- |
| 1 | [RateLimiting](RateLimiting/README.md) | Fake | Reject excess requests before provider work begins |
| 2 | [TokenBudgetControl](TokenBudgetControl/README.md) | Fake | Estimated input/output token admission before provider work |
| 3 | [ResponseCache](ResponseCache/README.md) | Fake | Exact in-memory answer reuse with explicit hit, miss, and insertion logs |
| 3 | [SemanticResponseCache](SemanticResponseCache/README.md) | Mixed | Exact-first hybrid answer reuse with real embeddings and cosine similarity |
| 4 | [ChatContextReduction](ChatContextReduction/README.md) | Real OpenAI | Compare full, trimmed, and summarized input using one shared demo history per mode |
| 5 | [RAG Context Control](RagContextControl/README.md) | Real OpenAI | Bound retrieved external context with top-K and similarity thresholds |

The Module 2 RAG sample is in `RagContextControl`, with project file `RagContextControl\RagContextControl.csproj` and assembly identity `RagContextControl`.

### Module 3 — Streaming, background responses, guardrails, and provider-neutral clients

| Clip | Project | Provider | Focus |
| --- | --- | --- | --- |
| 1 | [ResponseStreaming](ResponseStreaming/README.md) | Fake + opt-in OpenAI | Direct incremental SSE delivery, without an application queue |
| 3 | [ResponseStreamingBackpressureCancellation](ResponseStreamingBackpressureCancellation/README.md) | Fake + opt-in OpenAI | Add a bounded channel, demonstrate producer waits, then cancel and confirm cleanup |
| 4 | [BackgroundResponsePolling](BackgroundResponsePolling/README.md) | OpenAI | Submit once; poll the returned Location until completion |
| 4 | [BackgroundResponseStreaming](BackgroundResponseStreaming/README.md) | OpenAI | Stream, stop listening, and resume from a retained checkpoint |
| 5 | [ChatClientMiddleware](ChatClientMiddleware/README.md) | Fake only | One T04 before/after story: separate untrusted context and replace a prohibited disclosure |
| 5 | [StructuredOutput](StructuredOutput/README.md) | OpenAI | Two schema sources: a C# type or an explicit JSON schema, reinforced by a common prompt template |
| 6 | [ProviderFallback](ProviderFallback/README.md) | OpenAI → Ollama → ONNX | Portable text calls across internet, LAN service, and in-process inference; Scalar outage scenarios |

**Clip numbers 1, 3, 4, 5, and 6 are retained for course-material compatibility.** There is no separate Clip 2 project. The two request-streaming projects form the progression: direct delivery first, then bounded delivery and explicit cancellation. Clip 4 has two separate projects because polling and resumable streaming teach different delivery flows for provider-owned work.

Record the four webpages **beside their console logs**. The pages show delivery and client actions; numbered logs prove producer waits, cancellation cleanup, and background state transitions. Each project owns compact HTML/Bootstrap/vanilla JavaScript with only its lesson's controls. Keep internal panel scrolling for half-screen recording; no shared frontend framework, settings endpoint, or live telemetry endpoint is needed.

| Clip / sample | Run from the repository root | Webpage | Controls |
| --- | --- | --- | --- |
| 1 / Streaming | `dotnet run --project .\ResponseStreaming --launch-profile http` | `http://localhost:5098` | Provider, Start |
| 3 / Backpressure + cancellation | `dotnet run --project .\ResponseStreamingBackpressureCancellation --launch-profile http` | `http://localhost:5106` | Provider, Start, slow consumer, Cancel |
| 4 / Background polling | `dotnet run --project .\BackgroundResponsePolling --launch-profile http` | `http://localhost:5099` | Submit, Stop/Resume polling |
| 4 / Background streaming | `dotnet run --project .\BackgroundResponseStreaming --launch-profile http` | `http://localhost:5100` | Submit, Stop listening/Resume stream |

The two request-streaming pages keep both **Fake/OpenAI dropdown** options, initially selecting Fake, and send the required provider with each request. The two background-response pages use their single registered OpenAI Responses client and therefore have no provider control or provider parameter. Configure OpenAI before submitting background work. Scalar remains at `/scalar/v1` for inspection. Native EventSource cannot expose a failed HTTP response body; use its error hint, console logs, or Scalar when diagnosing a stream that cannot connect.

**Cancel is not background Stop/Resume.** Clip 3 closes the request, preserves partial text, and confirms producer cleanup. Clip 4 stops polling/listening without cancelling provider-owned OpenAI work. Polling demonstrates `POST → 202 Accepted → GET status → Completed`; background streaming demonstrates an SSE Location, a saved snapshot, and resumed deltas. Completed job state is released without a browser acknowledgement: if the final response is lost, a later request can receive 404. These are single-page, process-local demonstrations, not durable delivery guarantees.

**The T04 recording uses one project and two requests.** `ChatClientMiddleware` uses Scalar and a scripted Fake at `http://localhost:49341/scalar/v1`. `/unprotected` places a hostile reference document inside system instructions and produces a synthetic disclosure. `/protected` uses SharedFunction middleware to separate trusted instructions from untrusted reference data, then Response middleware replaces the prohibited disclosure on the same `ChatResponse`. The fake deliberately ignores the boundary so the output check must work; this does not prove broad model resistance. Classification-driven email redaction remains in the code, not as an extra live scenario. There is no provider selector, tool workflow, scenario matrix, schema request, or typed model-output parsing. The standalone injection and semantic-triage samples were consolidated out; the JSON HTTP envelope is transport only.

`StructuredOutput` uses Scalar at `http://localhost:5107/scalar/v1` for one small output shape: `category` and `summary`. `/generic_type` uses `GetResponseAsync<StructuredResult>`, which generates the schema from the C# type by default. `/json_schema` supplies an explicit schema through `ChatOptions.ResponseFormat` and non-generic `GetResponseAsync`, without a C# response type. Both reinforce their schema with the same JSON prompt template. OpenAI is the only shipped provider; deterministic substitutes exist only in tests. No custom validation middleware, JSON-mode comparison, confidence score, tools, or scenario matrix is taught. A matching structure is not proof of factual correctness.

**Clip 6 uses Scalar** at `http://localhost:5262/scalar/v1`. Explain provider registration before the three-stage chain: OpenAI over the internet, Ollama on the local network, then ONNX Runtime GenAI in process. Simulated outage scenarios skip stages, but the answering stage runs a real model. `IChatClient` makes the contract portable, not the providers' capabilities or output identical.

### Module 4 — Observability, evaluation, and production scale

| Clip | Project | Provider | Focus |
| --- | --- | --- | --- |
| 1 | [AIEndpointObservability](AIEndpointObservability/README.md) | Fake | Standard MEAI GenAI spans and metrics plus one custom truncation decision metric |
| 2 | [AIBehaviorEvaluations](AIBehaviorEvaluations/README.md) | Fake + opt-in OpenAI | Deterministic CI quality gates, custom evaluators, reports, and model-graded evaluations |
| 3 | [ScalingAndDeployment](ScalingAndDeployment/README.md) | Fake | Measured Container Apps scale-out, shared provider capacity, health probes, and configuration-driven failover |

### Shared and test projects

| Project | Purpose |
| --- | --- |
| `ChatDomain` | Shared chat request/response contracts used by focused samples |
| `FakeChatClientTool` | Deterministic `IChatClient`, failure scenarios, and provider-call statistics |
| `ResiliencyMiddleware` | Reusable timeout, retry, circuit-breaker, fallback, caching, rate-limit, budget, and accounting middleware |
| `SharedBehavior.Tests` | Cross-project xUnit behavior tests, including prompt-injection defense and observability coverage |
| `AIBehaviorEvaluations` | Dedicated deterministic and opt-in model-graded behavior evaluation tests and reports |

## Experimental APIs

Some samples intentionally exercise APIs that are experimental or prerelease in their referenced package versions:

- [ChatContextReduction](ChatContextReduction/README.md) uses experimental Microsoft.Extensions.AI chat reducers (`MEAI001`).
- [BackgroundResponsePolling](BackgroundResponsePolling/README.md) and [BackgroundResponseStreaming](BackgroundResponseStreaming/README.md) use the experimental OpenAI Responses client (`OPENAI001`) behind `IChatClient`.
- [AIEndpointObservability](AIEndpointObservability/README.md) follows evolving GenAI OpenTelemetry semantic conventions.

Treat these samples as focused demonstrations, review package release notes before production use, and revalidate behavior when package versions change.

## Additional links

- [.NET 10 documentation](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-10/overview)
- [ASP.NET Core fundamentals](https://learn.microsoft.com/aspnet/core/fundamentals/)
- [Microsoft.Extensions.AI libraries](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai)
- [Microsoft Agent Framework documentation](https://learn.microsoft.com/agent-framework/)
- [OpenTelemetry .NET](https://opentelemetry.io/docs/languages/dotnet/)
