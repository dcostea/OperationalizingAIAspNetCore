# Chat-client middleware

This minimal API demonstrates all three `IChatClient` middleware forms from `Microsoft.Extensions.AI`.

## Pipeline

```text
SharedFunction -> Response -> FunctionCalling -> OpenAI/tools
```

| Type | Demonstration | Operational scope |
| --- | --- | --- |
| SharedFunction | Redacts email from user messages | Runs once around the top-level chat call; input-focused and provider-neutral |
| Response | Adds received-at and token-usage metadata | Sees the complete `ChatResponse`, including provider usage |
| FunctionCalling | Constrains backward distance and audits execution | Runs once per tool call; terminal at this layer, so it owns the single `InvokeAsync` call |

The middleware is universal: it has no agent identity or session state.

The inner function-invocation loop can make multiple provider round trips. Function middleware runs once per requested tool invocation. Tool timing is written to structured logs and is not returned to the model as tool output.

## Run

```powershell
dotnet user-secrets --project ChatClientMiddleware set "OpenAI:ApiKey" "<api-key>"
dotnet run --project ChatClientMiddleware
```

```powershell
Invoke-RestMethod http://localhost:49341/chat -Method Post -ContentType application/json -Body '{"message":"Move backward 10 meters. Send updates to driver@example.com."}'
```

The model receives `[REDACTED-EMAIL]`, the backward tool receives at most five meters, and the API response exposes middleware timestamp and token metadata.
