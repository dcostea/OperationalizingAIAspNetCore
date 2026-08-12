# AI Endpoint Observability

This Module 3 sample instruments an `IChatClient` with `UseOpenTelemetry` and exposes recent in-process GenAI span metadata for a credential-free demonstration.

## What it demonstrates

- Correlation IDs, operation duration, status, model/provider metadata, and token usage when the provider reports it.
- The endpoint remains provider-neutral.
- `EnableSensitiveData` is explicitly `false`, so prompts, responses, function arguments, and results are not captured.
- The in-process `/telemetry` queue is a teaching viewer, not a production exporter or durable telemetry store.

The GenAI semantic conventions are evolving. Production applications should register the same activity source with an OpenTelemetry SDK and export to their approved backend.

## Run

```powershell
dotnet run --project AIEndpointObservability
```

```powershell
Invoke-RestMethod https://localhost:49391/chat `
  -Method Post `
  -ContentType "application/json" `
  -Body '{"message":"Explain why AI endpoint telemetry needs token usage."}' `
  -SkipCertificateCheck

Invoke-RestMethod https://localhost:49391/telemetry -SkipCertificateCheck
```

Do not enable `OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT` in environments where prompts or responses can contain sensitive data.
