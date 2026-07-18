# Copilot Instructions

## Project Guidelines
- This repository is a Pluralsight teaching sample. Preserve explicit, incremental demonstrations aligned to the stated learning objectives; prioritize clarity and observable operational behavior over production-only abstractions or micro-optimizations.
- For this Pluralsight teaching repository, avoid broad production-style option validation. Keep samples focused on isolated concepts and add validation only when it directly supports the concept being taught.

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