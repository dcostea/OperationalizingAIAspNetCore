# Streaming AI Responses

This .NET 10 ASP.NET Core sample demonstrates an AI response streamed to an HTTP client with Server-Sent Events (SSE). It supports the course objective of managing streaming responses, cancellation, backpressure, and long-running AI requests.

## What the sample demonstrates

- `RunStreamingAsync` produces response updates as the model generates them.
- `TypedResults.ServerSentEvents` writes each non-empty update to the HTTP response immediately.
- The endpoint's `CancellationToken` flows into the agent call.
- Disconnecting the HTTP client cancels the in-progress enumeration and provider operation.

The endpoint returns an `IAsyncEnumerable<string>`. ASP.NET Core requests the next item only after processing the current item, providing natural pull-based backpressure through the asynchronous enumeration. This does not impose an application-level buffer limit or a maximum stream duration.

## Configure the provider

Store credentials with user secrets:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>"
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>"
```

## Run the sample

```powershell
dotnet run --project ResponseStreaming
```

Open `https://localhost:7000`, or call the endpoint directly:

```powershell
curl.exe -N "https://localhost:7000/stream?message=Move%20forward%20five%20meters%2C%20then%20turn%20left."
```

The `-N` option disables curl output buffering so each SSE event is visible as it arrives.

## Cancellation demonstration

Start a stream with curl, then press `Ctrl+C` before it completes. The aborted HTTP request cancels the token passed to `RunStreamingAsync`, stopping work that no longer has a consumer.

Cancellation is different from a provider timeout:

- client disconnect or `Ctrl+C`: caller-initiated cancellation;
- provider attempt exceeds an application deadline: resilience timeout;
- stream remains connected but is slow: backpressure or provider latency.

Keeping these outcomes distinct is important for accurate operational telemetry and retry decisions.

## Operational boundaries

This focused sample intentionally does not add retry, timeout, rate-limit, or fallback middleware. The middleware in `ResiliencyMiddleware` currently implements only non-streaming delegates, so it must not be assumed to protect this endpoint.

A production streaming API should additionally consider:

- a maximum stream duration;
- first-token and total-stream latency telemetry;
- cancellation and provider-error metrics;
- bounded buffering when producers and consumers are decoupled;
- authentication and per-client concurrency limits;
- whether a partially emitted response can be retried safely.

Retrying after bytes have reached the caller can duplicate or corrupt the logical response. Streaming resilience therefore needs an explicit policy rather than reusing non-streaming retry behavior unchanged.
