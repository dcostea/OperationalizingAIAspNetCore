# AI endpoint observability

This Module 4, Clip 1 sample adds one custom operational metric to an instrumented `IChatClient`: responses truncated because they reached the model's output limit.

## What it demonstrates

- `UseOpenTelemetry` creates standard GenAI spans and instruments such as `gen_ai.client.operation.duration` and `gen_ai.client.token.usage`, with sensitive prompt and response capture disabled.
- ASP.NET Core instrumentation supplies the request activity that the MEAI span needs, while a sampler records only the GenAI `chat` activity. HTTP, Scalar, and OpenAPI spans stay out of this focused console output.
- Metrics use a 10-second interval and delta temporality, so each export reports activity since the previous export instead of repeatedly printing unchanged cumulative totals.
- Response middleware increments the one custom metric, `ai.responses.truncated`, only when `FinishReason` is `Length`.
- Serilog's ANSI console theme visually distinguishes the application logs, and a `[CUSTOM METRIC]` warning makes each increment immediately visible during the live demo.
- One deterministic truncated-response request supplies latency, fake token usage, a length finish reason, and the custom metric at no provider cost.

## Run

```powershell
dotnet run --project Observability
```

In Scalar, send a prompt longer than 20 characters, for example:

```text
Explain why AI endpoint observability matters in production.
```

The response has `finish_reason: length`. The warning appears immediately, while the next periodic metric export shows the increment recorded during that interval:

```text
[WRN] [CUSTOM METRIC] ai.responses.truncated +1 | response reached the output limit
Metric Name: ai.responses.truncated
Value: 1
```

Send `Explain` to contrast the behavior. Its response has `finish_reason: stop` and does not increment the metric.
