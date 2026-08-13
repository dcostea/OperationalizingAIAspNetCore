# Provider-agnostic fallback

This Module 3, Clip 4 progression keeps the endpoint dependent on one `IChatClient` while using OpenAI as the primary provider and local Ollama as the secondary provider.

The sample reuses the fallback middleware introduced in Module 1. It does not add retries or a circuit breaker; the new lesson is that provider abstraction makes a hosted-to-local fallback possible without changing endpoint code.

## Pipeline

```text
HTTP endpoint -> IChatClient -> OpenAI
						 transient failure -> Ollama
						 Ollama failure -> static response
```

Fallback is limited to the same eligible transient OpenAI HTTP outcomes taught in Module 1, plus timeout and open-circuit exceptions if those strategies are added outside this sample. Invalid requests and other non-transient failures are not silently sent to another provider. Caller cancellation is propagated.

## Configure providers

Start Ollama and install the configured model:

```powershell
ollama serve
ollama pull gemma4:e4b
ollama list
```

Store the OpenAI key outside source control:

```powershell
dotnet user-secrets --project ProviderAgnosticFallback set "AI:OpenAI:ApiKey" "<api-key>"
```

The default model IDs and Ollama endpoint are in `appsettings.json`.

## Primary success

```powershell
dotnet run --project ProviderAgnosticFallback
Invoke-RestMethod http://localhost:49404/chat -Method Post -ContentType application/json -Body '{"message":"Explain provider abstraction in one sentence."}'
```

A successful OpenAI response reports `provider` as `OpenAI`.

## Reproducible fallback

Set the teaching switch before starting the API:

```powershell
$env:Demo__ForcePrimaryFailure = "true"
dotnet run --project ProviderAgnosticFallback
```

Then send the same request:

```powershell
Invoke-RestMethod http://localhost:49404/chat -Method Post -ContentType application/json -Body '{"message":"Explain provider abstraction in one sentence."}'
```

The primary emits a deterministic HTTP 503-shaped provider failure. The existing fallback policy classifies it as transient and calls Ollama. The response reports `provider` as `Ollama` and visibly includes the Module 1 tier marker.

Clear the switch after the demonstration:

```powershell
Remove-Item Env:Demo__ForcePrimaryFailure
```

If Ollama is also unavailable, the fallback cascade returns the configured static message and reports `provider` as `Static`.

## Teaching boundary

The provider label is small operational metadata inferred from the established teaching markers. A production implementation would carry typed response metadata, evaluate provider capabilities, apply independent timeouts, and monitor the quality and capacity of every fallback tier.
