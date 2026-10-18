# Copilot Instructions

## Project Guidelines
- This repository is a Pluralsight teaching sample. Preserve explicit, incremental demonstrations aligned to the stated learning objectives; prioritize clarity and observable operational behavior over production-only abstractions or micro-optimizations.
- Each project should teach one clear concept and intentionally avoid production-perfect handling or combining multiple operational concerns in one sample.
- For this Pluralsight teaching repository, avoid broad production-style option validation. Keep samples focused on isolated concepts and add validation only when it directly supports the concept being taught.
- Avoid creating new teaching projects that duplicate concepts already demonstrated elsewhere in this repository; first compare against existing course samples and keep each project focused on a distinct learning objective.
- For Pluralsight slide decks, format speaker notes as progressive `[Click]` narration cues whenever possible. Align each click with the slide element revealed and keep narration natural and easy to read aloud.
- Prefer keeping small response shapes explicit and local for readability rather than extracting them into shared contract types that add indirection.
- Keep Serilog in the user's teaching sample projects even when simplifying them; the user likes Serilog.
- Demonstrate one operational concept at a time. Prefer Scalar for demos; use stress.ps1 only when Scalar cannot demonstrate the objective. Do not include /stats in the live demo unless strictly necessary; prefer existing logs and HTTP responses. Retain Serilog, add no libraries or workarounds for this refinement.

## Learning Objectives
- Pluralsight course name: Operationalizing AI-powered ASP.NET Core 10 Web APIs
- Course focus: Operational concerns of AI-enabled ASP.NET Core 10 Web APIs including reliability, cost control, observability, security, and performance when running LLM-powered endpoints in production.
- Out of scope: Introductory AI concepts, prompt engineering fundamentals, or basic AI endpoint creation already covered in earlier AI-augmented ASP.NET Core Web API courses.
- Assumed prior knowledge: Experience building ASP.NET Core Web APIs and familiarity with integrating AI services or LLM APIs into endpoints.
- Always ensure repository guidance, explanations, and code changes comply with and support these Pluralsight course learning objectives.

| Type | ID | Objective |
| --- | --- | --- |
| Terminal | T01 | Explain the operational challenges introduced when integrating LLM-based AI capabilities into ASP.NET Core Web APIs. |
| Terminal | T02 | Implement resilient AI endpoint patterns including retries, circuit breakers, and fallback model strategies. |
| Terminal | T03 | Design cost-aware AI APIs by managing token usage, prompt caching, and request throttling. |
| Terminal | T04 | Apply prompt-injection defenses and output validation strategies to secure AI-enabled endpoints. |
| Terminal | T05 | Implement streaming AI responses and manage cancellation, backpressure, and long-running requests in ASP.NET Core APIs. |
| Terminal | T06 | Instrument AI-enabled APIs using OpenTelemetry and structured logging to capture latency, token usage, and error telemetry. |
| Terminal | T07 | Abstract AI providers using modern .NET AI libraries such as Microsoft.Extensions.AI or Semantic Kernel to support model flexibility. |
| Terminal | T08 | Evaluate AI response quality and production capacity through automated evaluations, performance testing, and scaling analysis.

## Modules and Clips
* Module 1: Operational foundations and resilient AI endpoints  
  * Clip 1: Why AI endpoints are operationally different  
  * Clip 2: Fake chat client  
  * Clip 3: Timeout pattern
  * Clip 4: Retry pattern
  * Clip 5: Timeout pattern
  * Clip 6: Circuit breaker pattern
  * Clip 7: Fallback and graceful degradation patterns
* Module 2: Cost, throughput, and context  
  * Clip 1: Rate limiting, throttling, and provider quotas  
  * Clip 2: Token budgeting  
  * Clip 3: Response caching 
  * Clip 4: Handle chat history growth with chat reducers  
  * Clip 5: Handle context growth with minimal RAG  
* Module 3: Streaming, background responses, security, and provider-agnostic chat clients  
  * Clip 1: Streaming responses (`ResponseStreaming`)
  * Clip 3: Streaming with backpressure and cancellation (`ResponseStreamingBackpressureCancellation`)
  * Clip numbers are retained for course-material compatibility; there is no separate Clip 2 project.
  * Clip 4: Background responses for long-running tasks
  * Clip 5: Two focused projects: chat-client middleware (`ChatClientMiddleware`) and structured output (`StructuredOutput`)
  * Clip 6: Provider-agnostic chat clients
* Module 4: Observability, evaluations, and production capacity
  * Clip 1: Telemetry with OpenTelemetry and middleware metrics  
  * Clip 2: Evaluations in CI/CD  
  * Clip 3: Capacity testing and scale-out

| *Terminal Objectives: T01, T02 Enabling: explain why AI endpoints are operationally different; wrap the model call with retry, timeout, circuit breaker, and fallback.* 
---
Module 1 – Operational foundations and resilient AI endpoints |
| **Clip 1: Why AI endpoints are operationally different
An AI-powered endpoint cannot be operated like a REST endpoint: it carries a different cost, latency, and failure model, and it fails in ways classic error handling does not anticipate. Naming those pressures makes them manageable - and in an ASP.NET Core API built on Microsoft.Extensions.AI, the chat client pipeline is the right place for operational controls, where a policy can wrap every model call.** |
| **Clip 2: Fake chat client
Provider failures should be reproducible, not something you wait for in production. A fake chat client with switchable failure scenarios triggers slow responses, rate limits, and other faults on demand - deterministically and at no provider cost - so every pattern in this course can be tested against a failure you control.** |
| **Clip 3: Resilience patterns
Unprotected model calls turn a slow provider into duplicate work and frustrated users. Three core resilience patterns - timeout, retry, and circuit breaker - address that, with a clean division of responsibility: middleware decides whether an AI response is acceptable, while Polly decides how the system reacts when it is not.** |
| **Clip 4: Timeout pattern
A slow provider should produce a fast, predictable failure, not an unpredictable wait. Putting an upper bound on every model call achieves exactly that; choosing safe timeout values and telling the different timeout failure types apart makes the behavior diagnosable in production.** |
| **Clip 5: Retry pattern
Transient faults deserve a second attempt; persistent ones do not. Retry with backoff recovers from the first kind without amplifying load during the second - once you can tell them apart and account for the fact that one logical request may hide several attempts.** |
| **Clip 6: Circuit breaker pattern
When the provider stays unhealthy, the cheapest call is the one you never make. A circuit breaker fails fast through its closed, open, and half-open states, completing the progression: timeout limits waiting, retry absorbs temporary faults, and the breaker stops sustained failure from becoming sustained damage.** |
| **Clip 7: Fallback and graceful degradation
When the primary model cannot answer, the API should still say something useful: step down to a degraded but usable response instead of an error. Fallback is a controlled quality trade-off - an HTTP 200 must still mean a usable response - designed around the user's next best experience when full quality is not available.** |
| *Terminal Objective: T03* *Enabling: control request volume and token spend; cache prompts; bound uncontrolled context growth.* 
---
Module 2 – Cost, throughput, and context |
| **Clip 1: Rate limiting, throttling, and provider quotas
Left unprotected, one throttled caller can turn into unbounded traffic. Request volume belongs under your API's control, not the provider's quota: a 429 your API issues deliberately is very different from one the provider forces on you, and ASP.NET Core rate limiting rejects excess requests before any provider work is done.** |
| **Clip 2: Token budgeting
Tokens, not requests, are the unit of AI cost: two requests that look identical to a rate limiter can differ enormously in what they spend. Token-aware budgeting caps spend per caller and rejects over-budget work before the provider runs - because request permits and token permits protect different things.** |
| **Clip 3: Response caching
An API should not pay repeatedly for work it can safely reuse. Application response caching returns a stored response and skips the provider, while provider prompt caching still generates a new response but can reuse processing for an identical, sufficiently long input prefix. Demonstrate the first with built-in `UseDistributedCache()` and the second with real OpenAI usage metadata, where cached input tokens - not latency alone - provide the evidence.** |
| **Clip 4: Handle chat history growth with chat reducers
A growing conversation silently inflates the cost of every new question, because each turn pays for the full history again. Chat reducers bound what is sent - trimming or summarizing older turns - without losing the thread, and the API, not the caller, ends up owning the conversation state.** |
| **Clip 5: Handle context growth with minimal RAG
The model should receive the knowledge a question actually needs, not everything you know packed into the prompt. Retrieval acts as a context boundary separate from generation, keeping grounding affordable and closing the module's theme: requests are what callers send, tokens are what you pay for, and both need budgets.** |
| *Terminal Objectives: T04, T05, T07* *Enabling: stream responses with cancellation and backpressure; offload long-running work to background responses with a polling/status pattern; defend against prompt injection and validate output via middleware; keep providers swappable.* 
---
Module 3 – Streaming, background responses, security, and provider-agnostic chat clients |
| **Clip 1: Streaming responses
Forward provider text updates as SSE events without collecting the full answer or adding an application queue. Show incremental text and browser timings beside numbered console logs. Keep cancellation propagation safe from the start.** |
| **Clip 3: Streaming with backpressure and cancellation
Extend Clip 1 with a bounded channel, then demonstrate explicit Cancel within the same project. Simulate slow server-side consumption and use producer-wait logs to prove backpressure; the webpage shows configured capacity, not live queue occupancy. Preserve partial text and distinguish browser disconnection, request cancellation, and completed producer cleanup using the console logs. Keep only these two request-streaming projects and retain their Clip 1 and Clip 3 numbers.** |
| **Clip 4: Background responses for long-running tasks
Use two focused projects with Fake/OpenAI dropdowns. `BackgroundResponsePolling` submits one POST, returns 202 (Accepted) with a Location, and polls GET /background/{id} for the final result; Stop/Resume controls browser polling only. `BackgroundResponseStreaming` creates the provider response through GetStreamingResponseAsync with AllowBackgroundResponses, saves its first continuation checkpoint, and returns an SSE Location at /background/{id}/stream; Stop listening closes delivery only, while Resume stream uses the same job and a saved-text snapshot before new deltas. Neither project uses a mode checkbox. The API retains provider tokens; Fake simulates time-based progress without a worker. Completed job state is released without a browser acknowledgement, so a lost final response can leave a later request with 404. Keep this one-time-result limitation and the single-page polling demonstration explicit. Do not add retention infrastructure, backpressure, or provider-job cancellation to this lesson.** |
| **Clip 5: Separate middleware and structured-output lessons
Use two focused projects and Scalar. ChatClientMiddleware compares keyed `/unprotected` and `/protected` OpenAI clients. Retain all three middleware demonstrations: SharedFunction masks email addresses in the final user message, Response masks email addresses in assistant text, and FunctionCalling authorizes only `.org` recipients immediately before the simulated `SendEmail` side effect. Use the same three documented prompts against both endpoints. Keep Serilog, plain-text model output, and the HTTP answer envelope; use deterministic substitutes only in tests. Treat the regex and `.org` rule as narrow teaching policies, and do not claim prompt-injection defense or complete PII protection. StructuredOutput demonstrates one two-property output shape (category and summary) through two endpoints: /generic_type uses GetResponseAsync<StructuredResult>, relying on its default JSON schema response format; /json_schema uses non-generic GetResponseAsync and an explicit JSON schema in ChatOptions.ResponseFormat, without a C# response type. Show their common JSON template in the system prompt. Keep StructuredResult local to the sample and let each endpoint only read its response through response.Result or JsonElement. Do not add custom output-validation middleware, confidence scoring, JSON-mode comparison, a failure-scenario matrix, or broad option validation. Keep StructuredOutput non-streaming and tool-free, OpenAI-only in the sample, with offline substitutes confined to tests and retained Serilog decision logs. Schema compliance is not factual correctness.** |
| **Clip 6: Provider-agnostic chat clients
Use IChatClient so the endpoint depends on a common contract, not vendor SDK details. In ProviderFallback, explain provider registration first, then introduce the three-stage chain: Anthropic (the checked-in selection) or OpenAI over the internet, then an Ollama service on the local network, then ONNX Runtime GenAI in-process. Use Scalar outage scenarios that skip simulated-unavailable clients while the answering stage runs a real model. Keep the task non-streaming and text-only, retain Serilog and provider/location logs, and distinguish contract portability from identical capabilities or output. Do not repeat Module 1 retries, circuit breakers, cached/static fallback, or Module 4 performance tuning.** |
| *Terminal Objectives: T06, T08* *Enabling: instrument latency, token, and error telemetry; regression-test behavior in CI/CD; measure capacity and locate scaling bottlenecks.*
---
Module 4 – Observability, evaluations, and production capacity |
| **Clip 1: Telemetry with OpenTelemetry and middleware metrics
Move from minimal logging to structured logs plus OpenTelemetry spans, traces, and metrics, emitting custom metrics through IChatClient middleware for latency, token usage, errors, and fallback use.** |
| **Clip 2:  Evaluations in CI/CD
Use the Microsoft.Extensions.AI.Evaluation family to demonstrate behavioral release gates. Keep the custom deterministic support-policy gate as the short recording path; provide focused reference tests for all concrete Quality, NLP, and Safety evaluators in the pinned packages. Quality fixtures compare acceptable and deliberately flawed fixed answers (or retrieved context/tool selection); distinguish judge calibration from application regression testing. Live Quality methods instantiate their evaluators and visibly assert ordinal ratings (at least EvaluationRating.Good for acceptable answers, below Good for flawed answers), plus the library Failed flag. Keep real OpenAI judges separate from scripted offline contract tests. NLP runs offline and demonstrates that token overlap is not factual correctness. Scripted judge and Safety HTTP responses test wiring/interpretation only, not semantic quality or real safety. Keep all OpenAI and Azure Safety service tests explicit opt-ins, ordinary CI offline, and manual paid CI scoped to one selected evaluator by default. Safety uses a configured Foundry project and Azure CLI credentials, not an OpenAI client; do not provision resources or run paid calls automatically. Document experimental APIs, preview package versions, metric directions/thresholds, required contexts, and original image fixtures. Reject missing metrics, null scores/interpretations, inconclusive results, and error diagnostics rather than allowing empty results to pass. Existing generated-answer composite remains the model-generation example; the full catalog is reference material, not one oversized live demonstration.** |
| **Clip 3: Capacity testing and scale-out
Use one focused Fake-only local project with a Bootstrap/vanilla JavaScript web UI to compare identical burst workloads against one real API process and then three. Keep ordinary .js browser modules; no frontend framework or bundler. Register one unkeyed IChatClient with AddChatClient and the shared FakeChatClientTool, binding FakeChatClientOptions (Scenario.None, LatencyMs: 400); retain Serilog. No real/paid provider calls, provider selector, provider-specific packages, or UserSecretsId in this sample. Keep Replica and startup MaxConcurrency in CapacityOptions. Call IChatClient only after admission, forward cancellation, return its text and replica, and release the permit in finally; do not add an endpoint delay or fabricated answer. Browser defaults are 60 requests per run, burst size 3, and Concurrency per API 1, selectable as 1/2/3 independently of burst size. Run each selected configuration once; do not expose a repeat control in the UI. Before warmups, apply the limit to every selected replica via POST /capacity?maxConcurrency=2, with no request DTO or JSON body. Reject unsupported values with 400 and busy replicas with 409. ReplicaCapacity synchronizes semaphore replacement, admission, and release. This runtime limit is process-local and is not saved to appsettings; allow one local experiment at a time. Keep Test 1 API, Test 3 APIs, Stop test, and Clear results; remove Compare. Each action runs only its selected configuration once and appends a completed result row, including repeated configurations. Retain rows in page memory until Clear results or refresh; do not use browser storage. Test 1 contacts only the primary. Clear results clears the table, Details, and Last answer without changing controls or API limits and is disabled while testing. Failed startup checks and canceled runs preserve prior results without adding a row. Ports 61384–61386 are separate instances of the same app; all three launch profiles must already run for the three-API actions. Show numbered pale-yellow unsent boxes in a REQUESTS pool, moving into fixed-height, 320px-tall scrollable API panels at browser dispatch, not confirmed server admission; pending is blue, success green, rejection/failure red with black numbers. Keep numbered request boxes a fixed size regardless of request count; do not shrink them for larger workloads. Exclude warmups, reset the activity panels and refill the pool at each new test, and preserve unsent boxes on cancellation. Keep the visible table to APIs, Successful, Rejected 429, Reject %, Successful req/s, p50, p95, and Result. Put each row's original prompt, request count, burst size, per-API concurrency, targets, explicit failure reasons, and serving replica names in Details in table order with matching row numbers. Retain the Last answer dialog, with no browser CSV export. Compare runs with matching workloads and targets; changed controls must not rewrite earlier result metadata. Keep the results panel to buttons and the table, without an inline heading, run-count text, or comparison summary. Show the latest-run comparison of throughput ratio, rejection percentage-point change, p95 millisecond change, and total configured permits only in the Performance comparison popup; enable its button only for a matching pair. Match the same prompt, request count, burst size, and targets; isolate replica count or per-API permits, not both. Exclude transport/other failures and missing successful measurements. Label single-run observations as distinct from production sizing. Declare workload, successful-latency, and rejection targets before measuring, warm each participating replica, and reject results with transport/other failures. Keep repeated measurements in the PowerShell driver and require every script repeat to pass. For burst 3, 60 requests means 20 full bursts: one API with 1/2/3 permits normally yields 20/40/60 successes and 40/20/0 rejections; three APIs with one permit each normally yield 60 successes distributed 20/20/20. Scheduling can affect outcomes; artificial limits do not establish production sizing. Retain demo.ps1 as an optional PowerShell 7 driver using native Invoke-WebRequest and ForEach-Object -Parallel, default Requests 60, Concurrency 3 (burst size), and Runs 3; it reads initial server MaxConcurrency from configuration, not the browser's runtime setting. No Provider/AllowPaidCalls switches, C# load helper, or Windows PowerShell compatibility code. Keep the script's CSV and separate per-replica logs in its existing temporary output directory; keep Scalar for individual requests. Optional lower/higher bursts distinguish increased from sufficient capacity. Do not add provider saturation, a separate provider role, failover, cloud infrastructure, performance tuning, or another AI feature.** |

## Provider Errors
- When discussing provider errors for this repository, scope the analysis exclusively to OpenAI API HTTP responses and API error payloads; exclude SDK-specific exceptions such as Python APIConnectionError.
- For this .NET repository, use only the OpenAI documentation's API errors section; never include or rely on Python library error types or SDK-specific error taxonomies.

## AI Client Configuration
- Prefer `Microsoft.Extensions.AI.AddChatClient` over manually registering `IChatClient` aliases when modifying this repository.

## API Interaction
- Prefer Scalar for general API sample interaction.
- For the two request-streaming samples and two background-response samples, use compact HTML/Bootstrap/vanilla JavaScript webpages beside console logs. Preserve their distinct controls: request cancellation is not background Stop/Resume. Logs prove producer waits and server-side cleanup. Keep Scalar available for inspection; add no settings/availability endpoints, telemetry endpoints, or frontend frameworks.
- These four webpages start on Fake and explicitly send the selected provider on each initiating request. Require that API parameter; reject unknown providers with 400 and unconfigured OpenAI with a small 503 ProblemDetails check before client resolution. Keep both dropdown options visible; changing selection must not call a provider.

## Testing Guidelines
- In SharedBehavior.Tests, follow existing xUnit conventions: two-space indentation, sealed test classes, await using WebApplicationFactory instances, using HTTP clients and responses, and nested factories configuring the Testing environment and in-memory configuration.
- Integration tests should run offline with deterministic substitutes and no real provider calls.

---

Sat, 01 Aug 2026 00:00:00 GMT

# Resilience Story

## Overview
This narrative illustrates the evolution of an AI endpoint's resilience, highlighting the challenges encountered and the solutions implemented at each stage.

## Initial State: Direct AI Integration
The journey begins with a straightforward integration of an AI model into the ASP.NET Core Web API. The endpoint directly calls the AI model, fetching results based on user input. However, this method lacks resilience; any hiccup in the AI service or network issues leads to endpoint failures.

## Introducing Retries
To combat transient faults, a retry mechanism is introduced. The endpoint now retries the AI call upon failure, with increasing delay intervals (exponential backoff). This adjustment mitigates temporary glitches, significantly improving reliability.

## Circuit Breaker Implementation
Despite retries, there are situations where the AI service might be down for an extended period. To handle such scenarios, a circuit breaker is added. This pattern prevents the system from repeatedly attempting to call a potentially failing service, giving it time to recover. If the service remains unavailable beyond a predefined period, the circuit breaker trips, and the endpoint returns a predefined error response.

## Fallback Strategies
Even with retries and circuit breakers, there might be cases where the AI model provides unsatisfactory results (e.g., timeouts, incomplete responses). To address this, a fallback mechanism is implemented. The endpoint first attempts to get a response from the AI model; if unsuccessful, it falls back to a pre-defined static response or an alternative processing method.

## Client-Side Resilience
Recognizing that some issues might originate from the client-side (e.g., slow network, large request payloads), the client application is also optimized for resilience. This includes efficient payload management, request timeouts, and error handling logic to gracefully manage failed requests.

## Continuous Monitoring and Adaptation
Even after implementing these patterns, the journey doesn't end. The endpoint's performance is continuously monitored. Metrics like response times, error rates, and system load are tracked. This data informs further refinements and optimizations.

## Conclusion
Through iterative improvements and the strategic implementation of resilience patterns, the AI endpoint has transformed from a fragile integration to a robust, reliable component of the ASP.NET Core Web API. This journey underscores the importance of anticipating potential failures and proactively implementing solutions to ensure seamless operational continuity.