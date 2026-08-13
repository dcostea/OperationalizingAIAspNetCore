# AI endpoint observability

This Module 4, Clip 1 sample combines standard `IChatClient` OpenTelemetry spans with focused operational metrics and structured logs. Deterministic fake-provider scenarios make success, failure, usage, and fallback telemetry repeatable.

## What it demonstrates

- **Traces** explain one request path with HTTP and GenAI spans, duration, status, Trace ID, and Span ID.
- **Metrics** aggregate request duration, input/output tokens, stable error categories, and fallback tiers.
- **Structured logs** describe the operational outcome and carry Trace ID and Span ID for correlation.
- `EnableSensitiveData` is explicitly `false`, so prompts and responses are not captured by standard GenAI spans.
- Custom telemetry also avoids prompts, responses, user identifiers, request IDs, and exception messages in metric dimensions.

The GenAI semantic conventions are evolving. The custom meter uses low-cardinality teaching dimensions: provider, stable outcome, and fallback tier.

## Run

```powershell
dotnet run --project AIEndpointObservability
```

```powershell
Invoke-RestMethod https://localhost:49391/chat?scenario=success `
  -Method Post `
  -ContentType "application/json" `
  -Body '{"message":"Explain why AI endpoint telemetry needs token usage."}' `
  -SkipCertificateCheck

```

Observe the completed HTTP and GenAI spans, the structured completion log, and the periodically exported `ai.*` metrics.

## Deterministic outcomes

Use the same body with these URLs:

```powershell
# Provider success with fake token usage
Invoke-RestMethod 'https://localhost:49391/chat?scenario=success' -Method Post -ContentType application/json -Body '{"message":"Explain AI telemetry."}' -SkipCertificateCheck

# Stable provider_unavailable error metric and failed span
Invoke-RestMethod 'https://localhost:49391/chat?scenario=error' -Method Post -ContentType application/json -Body '{"message":"Explain AI telemetry."}' -SkipCertificateCheck

# Successful degraded response and fallback.tier=secondary
Invoke-RestMethod 'https://localhost:49391/chat?scenario=fallback' -Method Post -ContentType application/json -Body '{"message":"Explain AI telemetry."}' -SkipCertificateCheck
```

Caller cancellation records request duration and a cancellation log, but it does not increment `ai.requests.errors` because the provider did not fail.

## OTLP export

Console export is always enabled for the classroom demonstration. To also send traces and metrics to an OpenTelemetry Collector or Aspire Dashboard, set the standard OTLP endpoint before starting the API:

```powershell
$env:OTEL_EXPORTER_OTLP_ENDPOINT = 'http://localhost:4317'
dotnet run --project AIEndpointObservability
```

The collector or dashboard owns storage and visualization. The API remains configured through standard OpenTelemetry environment variables rather than a vendor-specific SDK.
