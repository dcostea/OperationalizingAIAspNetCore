# Provider-agnostic chat

This sample keeps the HTTP endpoint dependent only on `IChatClient` while `ChatClientFactory` selects OpenAI, Ollama, or ONNX Runtime GenAI at startup.

## Run with Ollama

The Ollama registration follows the `OllamaApiClient` pattern from the AgentFrameworkBook chat-client sample.

```powershell
ollama serve
ollama pull gemma4:e4b
ollama list
dotnet run --project ProviderAgnosticChat
```

The Ollama server at `localhost:11434` must be reachable from the API process. Local model downloads can require substantial disk, RAM, and CPU resources.

`AI:Provider` defaults to `Ollama` in `appsettings.json`.

## Switch to OpenAI

Store the API key outside source control and select the provider:

```powershell
dotnet user-secrets --project ProviderAgnosticChat set "AI:OpenAI:ApiKey" "<api-key>"
$env:AI__Provider = "OpenAI"
dotnet run --project ProviderAgnosticChat
```

Change `AI:OpenAI:ModelId` when another model is required.

## Switch to ONNX

Download a model exported for ONNX Runtime GenAI, set its directory, and select ONNX:

```powershell
$env:AI__Provider = "Onnx"
$env:AI__Onnx__ModelPath = "C:\models\phi-3.5-mini-instruct-onnx"
dotnet run --project ProviderAgnosticChat
```

The ONNX registration follows the AgentFrameworkBook sample: create `Config`, load `Model`, then expose `OnnxRuntimeGenAIChatClient` as `IChatClient`. Model loading occurs when the singleton is first resolved and consumes process memory. This sample uses the CPU package; execution-provider and hardware tuning are outside the clip.

## Call the endpoint

Open `/scalar` or call the endpoint directly:

```powershell
Invoke-RestMethod http://localhost:49321/chat -Method Post -ContentType application/json -Body '{"message":"Explain provider abstraction in one sentence."}'
```

Provider selection applies at startup, not per request. The endpoint does not change when the provider changes; only the factory changes the concrete `IChatClient`. Provider capabilities and output can still differ.
