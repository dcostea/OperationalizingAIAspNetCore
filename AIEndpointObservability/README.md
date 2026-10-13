# AI endpoint observability

This Module 4, Clip 1 sample adds one custom operational metric to an instrumented `IChatClient`: responses truncated because they reached the model's output limit.

## What it demonstrates

- `UseOpenTelemetry` creates standard GenAI spans and instruments such as `gen_ai.client.operation.duration` and `gen_ai.client.token.usage`, with sensitive prompt and response capture disabled.
- OpenTelemetry exports both the MEAI source/meter and ASP.NET Core request spans to the console.
- Response middleware increments the one custom metric, `ai.responses.truncated`, only when `FinishReason` is `Length`.
- A `[CUSTOM METRIC]` warning makes each increment immediately visible during the live demo.
- One deterministic truncated-response request supplies latency, fake token usage, a length finish reason, and the custom metric at no provider cost.

## Run

```powershell
dotnet run --project AIEndpointObservability
```

In Scalar, send a prompt longer than 20 characters, for example:

```text
Explain why AI endpoint observability matters in production.
```

The response has `finish_reason: length`. The warning appears immediately, while the next periodic metric export shows the updated cumulative value:

```text
[WRN] [CUSTOM METRIC] ai.responses.truncated +1 | response reached the output limit
Metric Name: ai.responses.truncated
Value: 1
```

Send `Explain` to contrast the behavior. Its response has `finish_reason: stop` and does not increment the metric.
