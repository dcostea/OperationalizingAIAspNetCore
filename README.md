# Operationalizing AI-powered ASP.NET Core 10 Web APIs

The supporting code repository for [**Operationalizing AI-powered ASP.NET Core 10 Web APIs**](https://www.pluralsight.com/courses/operationalizing-ai-powered-asp-dot-net-core-10-web-apis) on Pluralsight, by Daniel Costea.

Explore how to make AI-powered endpoints more reliable, cost-aware, responsive, and observable. The samples use ASP.NET Core Minimal APIs and Microsoft.Extensions.AI (MEAI), including the `IChatClient` abstraction, to demonstrate operational controls around model calls.

Each project is a focused course demonstration, not a complete production application. Start with the fake-provider samples to explore failure handling without credentials or model charges, then configure real providers for the AI-specific demonstrations.

## Course at a glance

| Module | Topics |
| --- | --- |
| 1 | Timeouts, retries, circuit breakers, and fallback responses |
| 2 | Request limits, token budgets, response and prompt caching, chat history reduction, and RAG context control |
| 3 | Streaming, cancellation and backpressure, background responses, guardrails, structured output, and provider fallback |
| 4 | OpenTelemetry observability, AI evaluations, and capacity testing |

Use the module/clip folders in `OperationalizingAIAspNetCore.slnx` to follow the course. The projects themselves live in top-level directories.

## Contents

- [Prerequisites and quick start](#prerequisites-and-quick-start)
- [API keys and model settings](#api-keys-and-model-settings)
- [Projects by module and clip](#projects-by-module-and-clip)
- [Browser demonstrations](#browser-demonstrations)
- [ProviderFallback: Ollama and ONNX setup](#providerfallback-ollama-and-onnx-setup)
- [Evaluation tests and CI](#evaluation-tests-and-ci)
- [Troubleshooting](#troubleshooting)

## Prerequisites and quick start

- Install the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet) or a compatible later SDK. **The course title refers to ASP.NET Core 10; the current repository targets `net11.0`.** Follow the checked-in project files when choosing your SDK.
- Use a terminal and your preferred .NET editor or IDE. The commands below use PowerShell syntax.
- For HTTPS profiles, trust the development certificate with `dotnet dev-certs https --trust`.
- Install provider/model prerequisites only for the samples you intend to run.

Clone the repository and build the solution:

```powershell
git clone https://github.com/dcostea/OperationalizingAIAspNetCore.git
Set-Location .\OperationalizingAIAspNetCore
dotnet restore .\OperationalizingAIAspNetCore.slnx
dotnet build .\OperationalizingAIAspNetCore.slnx --no-restore
```

Start a sample without an API key:

```powershell
dotnet run --project .\NoResiliency\NoResiliency.csproj
```

Keep the API terminal open, then open `/scalar` at the address printed at startup and try `POST /chat`. This sample intentionally simulates provider failures; an unsuccessful response can be the expected teaching outcome.

Run subsequent commands from the solution root. `dotnet run` does not open a browser automatically. Stop the process with Ctrl+C. Non-secret demonstration settings live in each project's `appsettings.json`; restart after changing startup configuration.

## API keys and model settings

The real-provider samples share one `UserSecretsId`: configuring the following settings once through `WebApiBasic` also configures the other projects using that store.

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<api-key>" --project .\WebApiBasic
dotnet user-secrets set "OpenAI:ModelId" "<chat-model-id>" --project .\WebApiBasic
dotnet user-secrets set "OpenAI:EmbeddingModelId" "<embedding-model-id>" --project .\WebApiBasic
dotnet user-secrets set "OpenAI:JudgeModelId" "<judge-model-id>" --project .\WebApiBasic
```

| Setting | Used by |
| --- | --- |
| `OpenAI:ApiKey` | All OpenAI calls, including embeddings and evaluation judges |
| `OpenAI:ModelId` | `WebApiBasic`, `ResponseCache`, `PromptCache`, `ChatContextReduction`, `RagContextControl`, the two request-streaming samples when OpenAI is selected, both background-response samples, `Guardrails`, `StructuredOutput`, and the internet stage of `ProviderFallback` |
| `OpenAI:EmbeddingModelId` | `RagContextControl` |
| `OpenAI:JudgeModelId` | `Evaluations`; its current quality tests judge predefined answers rather than generating them |

Set only the values needed for your chosen sample. Select a model supporting the feature being demonstrated: tool calls for `Guardrails`, native JSON-schema output for `StructuredOutput`, and Responses API background support for the background samples. Prompt-cache eligibility depends on the provider and model.

Environment variables override user secrets. Equivalent names are `OpenAI__ApiKey`, `OpenAI__ModelId`, `OpenAI__EmbeddingModelId`, and `OpenAI__JudgeModelId`. Set them in the process launching the API or tests. Avoid leaving unintended overrides active between demonstrations.

**Changing a shared setting affects every sample using that store.** Never commit populated secrets files or show credentials in logs, screenshots, requests, or recordings. User secrets keep values out of the repository but are not an encrypted production secret store. Use an approved secret store and restricted access for deployment.

Fake-only samples need no API keys. Real model calls, embeddings, summarization, and evaluation judgments can incur cost; output and timing can vary.

## Projects by module and clip

The clip numbers follow the solution's demo folders. Run a web sample with `dotnet run --project .\<Project>` and use the address printed at startup. For Scalar, append `/scalar` to that address; for browser demonstrations, open the base address. Launch profiles are defined in each web project's `Properties\launchSettings.json`. See below for evaluation commands and the capacity sample's multiple launch profiles.

| Module / clip | Project | Provider | Interface |
| --- | --- | --- | --- |
| 1 / 3 | `WebApiBasic` | OpenAI | Scalar |
| 1 / 3 | `NoResiliency` | Fake | Scalar |
| 1 / 6 | `ResiliencyTimeout` | Fake | Scalar |
| 1 / 8 | `ResiliencyTimeoutRetry` | Fake | Scalar |
| 1 / 10 | `ResiliencyTimeoutRetryCircuitBreaker` | Fake | Scalar |
| 1 / 12 | `ResiliencyTimeoutRetryCircuitBreakerFallback` | Fake primary and secondary | Scalar |
| 2 / 2 | `RateLimiting` | Fake | Scalar |
| 2 / 4 | `TokenBudgetControl` | Fake | Scalar |
| 2 / 6 | `ResponseCache` | OpenAI on cache misses | Scalar |
| 2 / 6 | `PromptCache` | OpenAI on every request | Scalar |
| 2 / 8 | `ChatContextReduction` | OpenAI, including summaries | Scalar |
| 2 / 10 | `RagContextControl` | OpenAI chat and embeddings | Scalar |
| 3 / 2 | `ResponseStreaming` | Fake or OpenAI | Browser page |
| 3 / 4 | `ResponseStreamingBackpressureCancellation` | Fake or OpenAI | Browser page |
| 3 / 6 | `BackgroundResponsePolling` | OpenAI | Browser page |
| 3 / 6 | `BackgroundResponseStreaming` | OpenAI | Browser page |
| 3 / 8 | `Guardrails` | OpenAI; simulated email tool | Scalar |
| 3 / 10 | `StructuredOutput` | OpenAI | Scalar |
| 3 / 12 | `ProviderFallback` | OpenAI, Ollama, then ONNX | Scalar |
| 4 / 2 | `Observability` | Fake | Scalar |
| 4 / 4 | `Evaluations` | Offline NLP or OpenAI judge | Test runner |
| 4 / 6 | `CapacityTesting` | Fake | Browser page |

The solution also includes four shared class libraries, which are used by the demos rather than launched separately:

| Library | Purpose |
| --- | --- |
| `ChatDomain` | Shared chat types |
| `FakeChatClientTool` | Fake chat provider and configurable failure scenarios |
| `ResiliencyMiddleware` | Reusable chat-client resilience components |
| `CostControlMiddleware` | Token-budget enforcement and rejection handling |

Most chat endpoints accept a JSON body such as `{"message":"Explain exponential backoff."}`. Use Scalar's endpoint descriptions for route-specific parameters. Keep the Serilog console visible to inspect decisions and outcomes.

### Settings worth checking before a demo

- **Resilience:** `FakeChatClientOptions` selects faults and timing; `ResiliencyOptions` configures the policies. The fallback sample also has `FakeChatClientOptionsSecondary`. Restart for fresh fake counters and circuit state.
- **Rate and token limits:** use `/chat/unprotected` and `/chat/protected` with the checked-in settings and no competing traffic. API and provider limits are separate. A token-budget output allowance is an estimate, not a generated-output cap.
- **Response caching:** `UseDistributedCache()` uses process-local `AddDistributedMemoryCache()`. Restart for an empty application cache; repeat the identical request to observe reuse without another OpenAI call. No Redis installation is needed.
- **Prompt caching:** the application sends the long checked-in `PromptCache\SystemPrompt.md` before the changing question. Send related requests close together and inspect `cached_input_tokens`; latency alone is not evidence of reuse. Restarting the API does not clear the provider's cache, and cache hits are not guaranteed.
- **Chat history:** `ChatContextOptions` configures reduction. Use `/chat/unreduced`, `/chat/trimmed`, and `/chat/summarized` sequentially. Histories are separate per mode but shared by callers in the process; restart to reset. Summarization makes additional paid calls.
- **RAG:** configure the embedding model, add facts through `/ingest`, then call `/chat`. `RagOptions:TopK` and `MinimumSimilarity` control retrieval. Facts are in memory; restart to clear them. Ingestion, retrieval embeddings, and answers can incur cost.
- **Guardrails:** `/chat` query flags `sharedFunction`, `responseMiddleware`, and `functionCallingMiddleware` enable input masking, output masking, and `.org` recipient authorization respectively. All default to false. These are narrow teaching rules, not complete PII or prompt-injection protection.
- **Structured output:** compare `/generic_type` and `/json_schema` with the same input. Schema compliance is not proof of factual correctness.
- **Observability:** the endpoint sets `MaxOutputTokens = 5`; the fake approximates four characters per token. Contrast a short prompt with a longer one, then wait for the ten-second metric export to inspect `app.ai.responses.truncated`.

## Browser demonstrations

These pages use local Bootstrap and vanilla JavaScript; there is no frontend framework or bundler to install. Open the API's page, not the HTML file directly. Keep console logs beside the page: browser timing and text alone do not prove server-side cleanup or producer waits.

### Streaming and background responses

Run the selected sample:

```powershell
dotnet run --project .\ResponseStreaming --launch-profile http
# Or:
dotnet run --project .\ResponseStreamingBackpressureCancellation --launch-profile http
dotnet run --project .\BackgroundResponsePolling --launch-profile http
dotnet run --project .\BackgroundResponseStreaming --launch-profile http
```

| Module / clip | Project | Controls |
| --- | --- | --- |
| 3 / 2 | `ResponseStreaming` | Choose Fake/OpenAI, compare Get non-streaming response with Start streaming response |
| 3 / 4 | `ResponseStreamingBackpressureCancellation` | Choose Fake/OpenAI, Start streaming, Slow server-side consumer, Cancel stream |
| 3 / 6 | `BackgroundResponsePolling` | Start background request, Stop polling, Resume polling |
| 3 / 6 | `BackgroundResponseStreaming` | Start background request, Stop listening, Resume stream |

The two request-streaming pages start on **Fake**, needing no credentials. Configure the shared OpenAI key/model before selecting **OpenAI**. Provider selection is sent on each initiating request; changing the dropdown makes no provider call.

In the backpressure sample, `StreamingOptions:ChannelCapacity` is **5** and `SlowConsumerDelayMs` is **250**. Fake `StreamingChunkDelayMs` is **50**. Enable slow consumption to fill the bounded channel and inspect producer-wait logs. These are chunks, not model tokens. Cancel preserves partial text and propagates request cancellation; inspect the console for completed producer cleanup. Configuration changes require a restart.

The background pages use **OpenAI only**, with no provider dropdown. Configure a background-capable model before submitting. One POST returns 202 and an API-owned Location. Stop/Resume controls delivery of the same operation, not provider cancellation or a fresh generation request. Continuation tokens remain inside the API.

Background response state is process-local and released after completion without browser acknowledgement. A lost final delivery can leave a later retrieval with 404; restarting also loses API state. These are single-page demonstrations, not durable delivery guarantees.

Request-streaming and background-streaming pages use native `EventSource`, whose error callback does not expose an HTTP response body. Inspect server logs for failures. Request cancellation does not guarantee that remote generation or billing stops.

### Capacity testing

This Fake-only page needs no provider settings. Start separate API processes in separate terminals:

```powershell
dotnet run --project .\CapacityTesting --launch-profile CapacityTesting
dotnet run --project .\CapacityTesting --launch-profile Replica2
dotnet run --project .\CapacityTesting --launch-profile Replica3
```

Open the base address printed by the primary `CapacityTesting` process. Test 1 API needs only the primary; Test 3 APIs needs all three launch profiles already running. The buttons send traffic; they do not start replicas. Append `/scalar` to the primary address for individual requests.

- Start with **60 requests**, **burst size 3**, and **Concurrency / API 1**. Declare p95 and rejection targets before the run. The fake delay is 400 ms.
- Compare Test 1 API and Test 3 APIs without changing the workload or targets. Each action runs one configuration once. Details retains each run's original settings; Performance comparison requires a matching pair.
- The browser applies concurrency 1, 2, or 3 through `POST /capacity?maxConcurrency=2`, with no JSON body. Busy replicas return 409; unsupported values return 400. This setting is process-local and resets on restart.
- Run one experiment at a time. Stop test preserves previous result rows; Clear results clears retained page results, not API configuration. Refresh loses results.
- Numbered boxes show browser dispatch and responses, not server queue occupancy. Local fake results are not production sizing.

`CapacityOptions:Replica` and `MaxConcurrency` set startup defaults. `Cors:AllowedOrigins` allows the primary page to call the other replicas. Keep the addresses in the launch profiles, browser replica URLs in `CapacityTesting\wwwroot\app.js`, and CORS configuration consistent.

## ProviderFallback: Ollama and ONNX setup

The current chain is **OpenAI over the internet -> Ollama service -> ONNX Runtime GenAI in process**. Configure OpenAI as above. Providers are initialized only when reached; prepare all three to run the full demonstration.

### Ollama

Install [Ollama](https://ollama.com/download) on the machine that will serve the model. Start the Ollama application/service, then download a model on that machine:

```powershell
ollama pull llama3.2:3b
ollama list
```

If Ollama is not already running as an application/service, start `ollama serve` in a separate terminal. Do not start a second server on an occupied port.

Configure the API to use the exact downloaded model tag:

```powershell
dotnet user-secrets set "Ollama:Endpoint" "<ollama-service-url>" --project .\ProviderFallback
dotnet user-secrets set "Ollama:ModelId" "llama3.2:3b" --project .\ProviderFallback
```

Set `Ollama:Endpoint` to the URL where the Ollama service is listening. Use `localhost` only when Ollama runs on the API host; otherwise use the reachable LAN host. On the Ollama machine, configure `OLLAMA_HOST` to listen on the intended network interface and restart Ollama. Allow access only from trusted clients through the firewall; do not expose an unauthenticated model service to the public internet. See the [Ollama FAQ](https://docs.ollama.com/faq) for network binding.

### ONNX Runtime GenAI

Download a model distribution compatible with **ONNX Runtime GenAI**, including its tokenizer, configuration, and model files. Point to the directory containing **`genai_config.json`**, not a lone `.onnx` file:

```powershell
dotnet user-secrets set "Onnx:ModelPath" "C:\models\<onnx-genai-model-directory>" --project .\ProviderFallback
```

The project references **`Microsoft.ML.OnnxRuntimeGenAI.Cuda`** for NVIDIA GPU inference. Install the matching CUDA/cuDNN prerequisites and use a model configured for the supported execution provider. Follow the [GenAI installation guide](https://onnxruntime.ai/docs/genai/howto/install.html) and [CUDA execution provider requirements](https://onnxruntime.ai/docs/execution-providers/CUDA-ExecutionProvider.html) for the actual native runtime version pulled by the project.

On Windows, the required CUDA/cuBLAS and cuDNN DLL directories must be on `PATH`. Restart Visual Studio or the terminal after changing the environment. An NVIDIA driver alone does not provide all required runtime DLLs. Do not mix native GenAI runtime variants; changing to CPU inference requires a matching package and model configuration, not just another path.

### Run the fallback sequence

```powershell
dotnet run --project .\ProviderFallback --launch-profile http
```

Open `/scalar` at the address printed at startup. Send the same `POST /chat` message while changing only `scenario`:

| Scenario | First stage attempted |
| --- | --- |
| `Normal` | OpenAI |
| `InternetUnavailable` | Ollama |
| `InternetAndLanUnavailable` | ONNX |
| `AllUnavailable` | No model call; HTTP 503 |

These scenarios simulate unavailable stages; answering stages run real models. Skipping a stage does not initialize its client. Missing configuration is not a simulated outage. Use console provider/location logs to identify which model answered; the common contract does not guarantee identical capabilities or output.

## Evaluation tests and CI

`Evaluations` uses xUnit with Microsoft.Testing.Platform. Run its standalone test runner with `dotnet run --project`, placing test arguments after `--`. This does not require a `global.json` test-runner setting. Use `--filter-class` or `--filter-method`, not VSTest-style filters.

Run the offline NLP examples without credentials:

```powershell
dotnet run --project .\Evaluations\Evaluations.csproj -- `
  --filter-class "Evaluations.NlpEvaluationTests" --zero-tests-policy strict
```

The quality tests use predefined conference answers and a paid OpenAI judge. Configure `OpenAI:ApiKey` and `OpenAI:JudgeModelId` in the shared store. They do not use a generating model. The fixture clears temperature for judge compatibility; other evaluator options retain their defaults.

Only run paid tests deliberately, selecting one method:

```powershell
dotnet run --project .\Evaluations\Evaluations.csproj -- `
  --filter-method "*.Groundedness_JudgesAgainstReference" `
  --zero-tests-policy strict --output Detailed --show-stdout All
```

Other methods are `Coherence_JudgesInternalStructure`, `Composite_RequiresRelevanceAndFluency`, and `ConferencePass_JudgesEligibilityAnswer`. Selecting a method runs all its theory rows. Coherence, Groundedness, and ConferencePass each have two rows; the composite has four rows and makes two evaluator judgments per row.

A positive quality verdict requires a rating of at least Good and `Failed == false`; negative teaching cases expect the opposite. A passing negative test means the judge rejected the prepared flaw, not that the answer is acceptable. These fixtures demonstrate evaluation behavior, not regressions in application-generated answers. Offline F1 measures word overlap, not factual correctness.

### CI reference configurations

`Evaluations\github-actions.yml` and `Evaluations\azure-pipelines.yml` are reference configurations, not ready-to-run pipelines for the current checkout. No GitHub Actions workflow is installed under `.github\workflows`.

- **SDK and runner:** the reference YAML files select .NET 10 and use `dotnet test --project`. Before enabling them, select an SDK supporting `net11.0` and replace the test invocations with the standalone-runner syntax above, retaining their filters and Release configuration. Alternatively, explicitly configure the Microsoft.Testing.Platform runner for `dotnet test`.
- **GitHub:** copy the reference workflow under `.github\workflows` and define `OPENAI_API_KEY` and `OPENAI_MODEL_ID` secrets; the latter is mapped to `OpenAI__JudgeModelId`.
- **Azure DevOps:** create a pipeline selecting `Evaluations\azure-pipelines.yml`; define `OPENAI_API_KEY` as secret and `OPENAI_MODEL_ID` as the judge model ID.
- The reference pipelines keep automatic runs offline. Manual paid runs require explicit opt-in and one selected evaluator. Preserve that separation when adapting the YAML. Do not run the test project unfiltered when only offline execution is intended.

Some samples use experimental or preview APIs, including chat reducers, background Responses support, and the NLP evaluation package. Consult the checked-in project package references when selecting compatible SDKs and models.

## Troubleshooting

- **Unsupported target framework:** check `dotnet --list-sdks` and install an SDK supporting the project's target framework.
- **Provider authentication or model errors:** check the required shared settings, active environment-variable overrides, and whether your model supports the requested feature. Do not include API keys when sharing logs.
- **Unexpected limits, failures, or cached answers:** check `appsettings.json` and console logs. Many samples deliberately reject requests or simulate faults. Restart to reset process-local state.
- **Browser page or API unavailable:** keep the sample running and use its startup address. Open browser demos at the base address and Scalar demos at `/scalar`; do not open HTML files directly.
- **Local model initialization fails:** check the Ollama model tag and service reachability, or the ONNX model directory and matching native GPU dependencies.

These demonstrations simplify state management, authorization, and failure handling to keep individual concepts visible. In-memory histories, caches, and background-operation state are not durable or isolated for production use, and sample guardrails are not a complete security boundary.
