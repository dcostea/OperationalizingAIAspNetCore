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
| Terminal | T08 | Evaluate performance, scaling, and deployment considerations for production AI APIs running in cloud environments.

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
  * Clip 1: Streaming, cancellation, and backpressure  
  * Clip 2: Background responses for long-running tasks  
  * Clip 3: Securing endpoints with middleware and guardrails  
  * Clip 4: Provider-agnostic chat clients  
* Module 4: Observability, evaluation, and production scale  
  * Clip 1: Telemetry with OpenTelemetry and middleware metrics  
  * Clip 2: Evaluations in CI/CD  
  * Clip 3: Scaling, deployment, and failover  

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
An API should not pay repeatedly for answers it has already produced. Caching responses in the chat client pipeline reuses them - exactly when prompts match, semantically when they merely resemble each other - with one caveat that matters: similarity between questions does not guarantee equivalence between answers, so the cache needs a guard against serving a wrong one.** |
| **Clip 4: Handle chat history growth with chat reducers
A growing conversation silently inflates the cost of every new question, because each turn pays for the full history again. Chat reducers bound what is sent - trimming or summarizing older turns - without losing the thread, and the API, not the caller, ends up owning the conversation state.** |
| **Clip 5: Handle context growth with minimal RAG
The model should receive the knowledge a question actually needs, not everything you know packed into the prompt. Retrieval acts as a context boundary separate from generation, keeping grounding affordable and closing the module's theme: requests are what callers send, tokens are what you pay for, and both need budgets.** |
| *Terminal Objectives: T04, T05, T07* *Enabling: stream responses with cancellation and backpressure; offload long-running work to background responses with a polling/status pattern; defend against prompt injection and validate output via middleware; keep providers swappable.* 
---
Module 3 – Streaming, background responses, security, and provider-agnostic chat clients |
| **Clip 1: Streaming, cancellation, and backpressure
Replace a request-response endpoint with end-to-end HTTP streaming, propagate cancellation tokens so work stops on client disconnect, and handle slow consumers and unbounded buffering.** |
| **Clip 2:  Background responses for long-running tasks
Show why using the request-response HTTP pattern with a bigger timeout is the wrong fix for truly long-running AI calls, then implement the background responses pattern: a POST that returns 202 (Accepted) with a status URL and a ContinuationToken, plus a polling endpoint (GET /job/{id}) that returns the result once it is ready.** |
| **Clip 3: Securing endpoints with middleware and guardrails
Add IChatClient middleware for input filtering and redaction, and output inspection, validation, and policy-based rejection as reusable, cross-cutting controls instead of per-endpoint code (guardrails). Add IChatClient middleware for input filtering and redaction, and output inspection and validation as reusable guardrails. Exercise them with a prompt‑injection attempt and an invalid or unsafe output case, verifying that normal requests and responses pass while policy‑breaking ones are rejected or replaced with safe fallbacks.** |
| **Clip 4: Provider-agnostic chat clients
Use IChatClient as a chat client abstraction so the endpoint depends on capabilities, not vendor SDK details, switch providers behind the same contract, and add fallback to an alternate or local model.** |
| *Terminal Objectives: T06, T08* *Enabling: instrument latency, token, and error telemetry; regression-test behavior in CI/CD; plan scaling, deployment, and failover.* 
---
Module 4 – Observability, evaluation, and production scale |
| **Clip 1: Telemetry with OpenTelemetry and middleware metrics
Move from minimal logging to structured logs plus OpenTelemetry spans, traces, and metrics, emitting custom metrics through IChatClient middleware for latency, token usage, errors, and fallback use.** |
| **Clip 2:  Evaluations in CI/CD
Use Microsoft.Extensions.AI.Evaluations library to regression-test provider, model, instruction, and middleware/policy changes, proving that uptime alone is not enough and that behavior quality must be verified before release.** |
| **Clip 3: Scaling, deployment, and failover
Run a short load test against a single‑region deployment, then scale out and add configuration‑driven regional/provider failover to compare behavior under the same stress. Use a cloud deployment checklist (quotas, health checks, failover, secrets, scale‑out limits) to judge if the API is production‑ready.** |

## Provider Errors
- When discussing provider errors for this repository, scope the analysis exclusively to OpenAI API HTTP responses and API error payloads; exclude SDK-specific exceptions such as Python APIConnectionError.
- For this .NET repository, use only the OpenAI documentation's API errors section; never include or rely on Python library error types or SDK-specific error taxonomies.

## AI Client Configuration
- Prefer `Microsoft.Extensions.AI.AddChatClient` over manually registering `IChatClient` aliases when modifying this repository.

## API Interaction
- Prefer Scalar for API sample interaction; do not replace Scalar with a custom wwwroot page unless a custom browser client is necessary to demonstrate behavior Scalar cannot show.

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