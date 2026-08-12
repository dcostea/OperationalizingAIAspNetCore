# Copilot Instructions

## Project Guidelines
- This repository is a Pluralsight teaching sample. Preserve explicit, incremental demonstrations aligned to the stated learning objectives; prioritize clarity and observable operational behavior over production-only abstractions or micro-optimizations.
- For this Pluralsight teaching repository, avoid broad production-style option validation. Keep samples focused on isolated concepts and add validation only when it directly supports the concept being taught.
- Avoid creating new teaching projects that duplicate concepts already demonstrated elsewhere in this repository; first compare against existing course samples and keep each project focused on a distinct learning objective.
- For Pluralsight slide decks, format speaker notes as progressive `[Click]` narration cues whenever possible. Align each click with the slide element revealed and keep narration natural and easy to read aloud.
- Prefer keeping small response shapes explicit and local for readability rather than extracting them into shared contract types that add indirection.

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

## Provider Errors
- When discussing provider errors for this repository, scope the analysis exclusively to OpenAI API HTTP responses and API error payloads; exclude SDK-specific exceptions such as Python APIConnectionError.
- For this .NET repository, use only the OpenAI documentation's API errors section; never include or rely on Python library error types or SDK-specific error taxonomies.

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