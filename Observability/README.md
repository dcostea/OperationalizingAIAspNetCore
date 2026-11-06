# AI endpoint observability

This Module 4, Clip 1 sample shows standard GenAI telemetry first, then adds one focused custom metric for an application-specific operational condition: responses truncated because they reached the model's output limit.

## What it demonstrates

- `UseOpenTelemetry` creates standard GenAI spans and instruments such as `gen_ai.client.operation.duration` and `gen_ai.client.token.usage`, with sensitive prompt and response capture disabled.
- ASP.NET Core instrumentation supplies the request activity that the MEAI span needs, while a sampler records only the GenAI `chat` activity. HTTP, Scalar, and OpenAPI spans stay out of this focused console output.
- Metrics use a 10-second interval and delta temporality, so each export reports activity since the previous export instead of repeatedly printing unchanged cumulative totals.
- Standard tracing records `gen_ai.response.finish_reasons` on each model-call span.
- `TruncatedResponseMetricMiddleware` intercepts the response from the next chat client in the pipeline and promotes `FinishReason.Length` into the application-defined aggregate counter `app.ai.responses.truncated`, measured in responses and suitable for dashboards and alerts.
- The middleware observes and returns the response unchanged; it does not truncate, retry, or continue the answer.
- Serilog's ANSI console theme visually distinguishes the application logs from OpenTelemetry console output.
- Serilog forwards events to the OpenTelemetry logging provider with structured properties, formatted messages, and scope support. Default logging providers are cleared to avoid an extra console copy; the Serilog sink and OpenTelemetry exporter deliberately show the same event in two formats.
- The endpoint requests at most five output tokens through the provider-neutral `ChatOptions.MaxOutputTokens` property. The fake client honors that standard option deterministically, supplying latency, fake token usage, a length finish reason, and the custom metric at no provider cost.

## Run

```powershell
dotnet run --project Observability
```

In Scalar, send a prompt long enough to exceed the five-output-token limit (the fake estimates one token per four characters), for example:

```text
Explain why AI endpoint observability matters in production.
```

The response has `finish_reason: length`. Its GenAI span contains the standard finish-reason attribute, while the next periodic metric export shows the custom counter increment recorded during that interval:

```text
Metric Name: app.ai.responses.truncated
Value: 1
```

Send `Explain` to contrast the behavior. Its response has `finish_reason: stop` and does not increment the metric.

For either request, compare Serilog's `Chat completed` line with the OpenTelemetry log record. The latter includes a `FinishReason` attribute, the original message template, the formatted message, and `TraceId`/`SpanId` matching the HTTP request activity. Prompt and response text are not logged.
