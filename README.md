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
dotnet test SharedBehavior.Tests/SharedBehavior.Tests.csproj --no-build
```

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

Projects marked **Fake** use the shared `FakeChatClient` and need no provider credentials. They make failures, counters, output, and timing repeatable for teaching and tests. **Real** projects call an external or local model and can incur cost; their latency, output, quotas, and errors are not deterministic. **Mixed** projects deliberately combine real embeddings with fake chat. **Configurable** projects select among local and hosted providers at startup.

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

### Module 3 — Streaming, background responses, security, and provider-neutral clients

| Clip | Project | Provider | Focus |
| --- | --- | --- | --- |
| 1 | [ResponseStreaming](ResponseStreaming/README.md) | Real OpenAI | Basic agent response streaming over SSE and cancellation |
| 1 | [ControlledResponseStreaming](ControlledResponseStreaming/README.md) | Fake | Deadline, bounded buffering, backpressure, and disconnect behavior |
| 2 | [BackgroundResponse](BackgroundResponse/README.md) | Real OpenAI | Provider-managed background responses and polling |
| 3 | [PromptInjectionDefense](PromptInjectionDefense/README.md) | Fake | Trust boundaries for policy, user input, and retrieved text |
| 3 | [StructuredResponseValidation](StructuredResponseValidation/README.md) | Real OpenAI | Schema-constrained output plus semantic validation |
| 3 | [ChatClientMiddleware](ChatClientMiddleware/README.md) | Real OpenAI | Input redaction, response metadata, and constrained tool execution |
| 3 | [GuardrailedChatPipeline](GuardrailedChatPipeline/README.md) | Fake | Composed redaction, trust boundaries, output validation, and safe replacement |
| 4 | [ProviderAgnosticChat](ProviderAgnosticChat/README.md) | Configurable | OpenAI, Ollama, or ONNX Runtime GenAI behind `IChatClient` |
| 4 | [ProviderAgnosticFallback](ProviderAgnosticFallback/README.md) | OpenAI + Ollama | Hosted primary to local secondary fallback behind one `IChatClient` |

[AgentMiddleware](AgentMiddleware/README.md) remains an optional advanced sample for agent, response, and function-calling middleware; it is not required for the four core Module 3 clips.

### Module 4 — Observability, evaluation, and production scale

| Clip | Project | Provider | Focus |
| --- | --- | --- | --- |
| 1 | [AIEndpointObservability](AIEndpointObservability/README.md) | Fake | Safe GenAI spans, correlated structured logs, latency/token/error/fallback metrics, and OTLP export |
| 2 | [AIBehaviorEvaluations](AIBehaviorEvaluations/README.md) | Fake + opt-in OpenAI | Deterministic CI quality gates, custom evaluators, reports, and model-graded evaluations |
| 3 | [Scaling, deployment, and failover options](Module04/Clip03/README.md) | Proposed | Three lesson designs and a recommended measured scale-out/failover sequence; implementation not selected |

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
- [BackgroundResponse](BackgroundResponse/README.md) uses experimental OpenAI Responses client and continuation/background-response APIs (`OPENAI001` and `MEAI001`).
- [ResponseStreaming](ResponseStreaming/README.md) references a prerelease `Microsoft.Agents.AI.Hosting` package.
- [AIEndpointObservability](AIEndpointObservability/README.md) follows evolving GenAI OpenTelemetry semantic conventions.

Treat these samples as focused demonstrations, review package release notes before production use, and revalidate behavior when package versions change.

## Additional links

- [.NET 10 documentation](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-10/overview)
- [ASP.NET Core fundamentals](https://learn.microsoft.com/aspnet/core/fundamentals/)
- [Microsoft.Extensions.AI libraries](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai)
- [Microsoft Agent Framework documentation](https://learn.microsoft.com/agent-framework/)
- [OpenTelemetry .NET](https://opentelemetry.io/docs/languages/dotnet/)
