# Provider portability with three-provider fallback

**Module 3, Clip 6 · T07:** keep one endpoint on `IChatClient` while changing where inference runs.

```text
OpenAI (internet) → Ollama (local network) → ONNX Runtime GenAI (in process)
```

The endpoint depends on one `IChatClient`.

Read `Program.cs` registration first: `AddKeyedChatClient` registers `INTERNET`, `LAN`, and `IN_PROCESS`, then `AddChatClient` registers the composite. Keyed clients are resolved only when reached. DI owns their disposal; disposing the composite does not dispose those clients.

`IChatClient` provides one call contract and lets the fallback mechanism stay outside the endpoint. It does not make provider capabilities, model quality, output, or failures identical.

## Configure the providers

For OpenAI, supply an API key and a model ID supported by the Responses API:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project .\ProviderFallback
dotnet user-secrets set "OpenAI:ModelId" "<your-model>" --project .\ProviderFallback
```

Configure a reachable Ollama service with a model already downloaded on that service. Use its LAN address for a separate machine; `localhost` below is for a service on the API host:

```powershell
$env:Ollama__Endpoint = "http://localhost:11434"
$env:Ollama__ModelId = "<your-ollama-model>"
```

Configure an ONNX Runtime GenAI model directory containing the model, tokenizer, and `genai_config.json`:

This project uses `Microsoft.ML.OnnxRuntimeGenAI.Cuda` for NVIDIA GPU inference. Use a CUDA-compatible model and install the matching CUDA and cuDNN prerequisites described in the [ONNX Runtime GenAI installation guide](https://onnxruntime.ai/docs/genai/howto/install.html). The model's execution provider and the native runtime package must agree: the CPU-only `Microsoft.ML.OnnxRuntimeGenAI` package cannot load a model configured for CUDA. Reference only one native GenAI runtime variant.

Version `0.18.0` brings in ONNX Runtime GPU `1.31.0`, which requires CUDA 13 and cuDNN 9 for CUDA 13. Follow the [CUDA execution provider requirements](https://onnxruntime.ai/docs/execution-providers/CUDA-ExecutionProvider.html). On Windows, put the directories containing the CUDA runtime/cuBLAS DLLs and cuDNN DLLs on `PATH`, then restart Visual Studio so the API inherits the updated environment. An installed NVIDIA driver or a toolkit directory alone does not supply those runtime DLLs. A missing `cublasLt64_13.dll` means the CUDA 13 cuBLAS runtime is absent or not discoverable; changing the model path will not fix it.

```powershell
$env:Onnx__ModelPath = "C:\models\<onnx-genai-model-directory>"
```

Only providers that are actually reached need usable configuration and model prerequisites. A normal internet response does not connect to Ollama or load the ONNX model; a simulated skip does not initialize that adapter at all. Configure all three providers before recording the complete sequence. The sample does not prevalidate every provider's configuration, and missing configuration is not a simulated outage.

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

Record the rows in order with the same message: `Normal` → `InternetUnavailable` → `InternetAndLanUnavailable` → `AllUnavailable`. With the reached models configured and available, the first three return HTTP 200 from OpenAI, Ollama, and ONNX respectively; the last returns HTTP 503 without a model call.

Only failures classified as unavailable by `IsUnavailable` advance the chain. For OpenAI API HTTP responses, that includes 408 and 5xx, not 400, 401, or 429. Caller cancellation and application errors do not advance it; a provider-side cancellation when the caller's token is not canceled is treated as unavailable. Propagating asynchronous cancellation is not a guarantee that remote work or billing stops. There is no retry, circuit breaker, cache, static answer, or streaming in this sample.
