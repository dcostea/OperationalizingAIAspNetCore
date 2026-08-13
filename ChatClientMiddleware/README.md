# Chat-client middleware

This minimal API demonstrates the three `IChatClient` middleware forms from `Microsoft.Extensions.AI` around one request.

## Pipeline

```text
SharedFunction -> Response -> FunctionCalling -> OpenAI/tools
```

| Type | Demonstration | Operational scope |
| --- | --- | --- |
| SharedFunction | Redacts email from user messages | Runs once around the top-level chat call; input-focused and provider-neutral |
| Response | Adds received-at and token-usage metadata | Sees the complete `ChatResponse`, including provider usage |
| FunctionCalling | Constrains backward distance and audits execution | Runs once per tool call; terminal at this layer, so it owns the single `InvokeAsync` call |

The key distinction is where each middleware runs: around the top-level call, around the completed response, or around each tool invocation.

## Run

```powershell
dotnet user-secrets --project ChatClientMiddleware set "OpenAI:ApiKey" "<api-key>"
dotnet run --project ChatClientMiddleware
```

Open `/scalar` or call the endpoint directly:

```powershell
Invoke-RestMethod http://localhost:49341/chat -Method Post -ContentType application/json -Body '{"message":"Move backward 10 meters. Send updates to driver@example.com."}'
```

The model receives `[REDACTED-EMAIL]`, the backward tool receives at most five meters, and the API response exposes middleware timestamp and token metadata.
