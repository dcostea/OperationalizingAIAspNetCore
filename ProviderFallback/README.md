# Provider portability with three-stage fallback

**Module 3, Clip 6 · T07:** keep one endpoint on `IChatClient` while changing where inference runs.

```text
OpenAI or Anthropic (internet) → Ollama (local network) → ONNX Runtime GenAI (in process)
```

The endpoint depends on one `IChatClient`. It forwards the caller's message as a non-streaming, plain-text chat request; it adds no summarization instruction. A composite `FallbackChatClient` sends that same request through the provider adapters in order. The provider that answers runs a real model. Simulated outage scenarios skip unavailable stages without resolving their clients, making the fallback order easy to demonstrate without repeating Module 1 retry or circuit-breaker lessons.

Read `Program.cs` registration first: `AddKeyedChatClient` registers `INTERNET`, `LAN`, and `IN_PROCESS`, then `AddChatClient` registers the composite. The internet selection is computed once and shared by its adapter registration and response/log label. Keyed clients are resolved only when reached. DI owns their disposal; disposing the composite does not dispose those clients.

`IChatClient` provides one call contract and lets the fallback mechanism stay outside the endpoint. It does not make provider capabilities, model quality, output, or failures identical.

## Configure the providers

The checked-in `appsettings.json` currently selects **Anthropic** through `AI:InternetProvider`. Selection is case-insensitive for `Anthropic`; an absent or unknown setting selects **OpenAI**, preserving the code's default behavior. Restart the app after changing this selection.

For Anthropic, supply an API key and an accessible model ID:

```powershell
dotnet user-secrets set "Anthropic:ApiKey" "<your-api-key>" --project .\ProviderFallback
dotnet user-secrets set "Anthropic:ModelId" "<your-model>" --project .\ProviderFallback
$env:AI__InternetProvider = "Anthropic"
```

For the OpenAI alternative, supply an API key and a model ID supported by the Responses API, and override the checked-in selection:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project .\ProviderFallback
dotnet user-secrets set "OpenAI:ModelId" "<your-model>" --project .\ProviderFallback
$env:AI__InternetProvider = "OpenAI"
```

Configure a reachable Ollama service with a model already downloaded on that service. Use its LAN address for a separate machine; `localhost` below is for a service on the API host:

```powershell
$env:Ollama__Endpoint = "http://localhost:11434"
$env:Ollama__ModelId = "<your-ollama-model>"
```

Configure an ONNX Runtime GenAI model directory containing the model, tokenizer, and `genai_config.json`:

```powershell
$env:Onnx__ModelPath = "C:\models\<onnx-genai-model-directory>"
```

Only stages that are actually reached need usable configuration and model prerequisites. A normal internet response does not connect to Ollama or load the ONNX model; a simulated skip does not initialize that adapter at all. Configure all three stages before recording the complete sequence. The sample does not prevalidate every provider's configuration, and missing configuration is not a simulated outage.

Model setup/downloads and live calls are manual. Internet calls may incur provider charges. Offline tests replace the keyed clients and do not call or download models.

## Run the Scalar demo

```powershell
dotnet run --project .\ProviderFallback --launch-profile http
```

Open **http://localhost:5262/scalar/v1** and call `POST /chat` with:

```json
{
  "message": "The shipment arrived late. Support refunded the delivery fee. The customer accepted the resolution."
}
```

Change only the `scenario` query parameter:

| Scenario | Reached model |
|---|---|
| `Normal` | Internet first; provider failures advance the chain |
| `InternetUnavailable` | Ollama first, then ONNX if Ollama fails |
| `InternetAndLanUnavailable` | ONNX only |
| `AllUnavailable` | No model call; HTTP 503 |

Record the rows in order with the same message: `Normal` → `InternetUnavailable` → `InternetAndLanUnavailable` → `AllUnavailable`. With the reached models configured and available, the first three return HTTP 200 from the selected internet provider, Ollama, and ONNX respectively; the last returns HTTP 503 without a model call. The response identifies the answering `provider`, its `location`, and whether fallback was used. Serilog shows each skipped, called, unavailable, and answering stage.

Only failures classified as unavailable by `IsUnavailable` advance the chain. For OpenAI API HTTP responses, that includes 408 and 5xx, not 400, 401, or 429. Caller cancellation and application errors do not advance it; a provider-side cancellation when the caller's token is not canceled is treated as unavailable. Propagating asynchronous cancellation is not a guarantee that remote work or billing stops. There is no retry, circuit breaker, cache, static answer, or streaming in this sample.
