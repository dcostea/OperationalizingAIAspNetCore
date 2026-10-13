# 1 — Streaming

Module 3, Clip 1 (T05). Forward text as it arrives instead of collecting the full answer.

## Run and demonstrate

```powershell
dotnet run --project .\ResponseStreaming --launch-profile http
```

Open `http://localhost:5098` beside the console. Run the default prompt once with **Get non-streaming response**, then again with **Start streaming response**. The compact half-screen layout keeps the answer visible; answer and activity scroll independently. Phone-width screens stack the panels.

- **Webpage:** the complete response appears all at once, while the streamed answer grows; compare **First text** with **Elapsed** and watch **Chunks**.
- **Console:** `[HTTP REQUEST] NON-STREAM` or `[HTTP REQUEST] STREAM` begins the endpoint call. `[HTTP RESPONSE]` shows when the endpoint returns its response; streaming then reports completion and its text-chunk count.
- Choose **Fake** or **OpenAI** before either action. There is no slow-consumer switch or Cancel button in this first lesson.

`ChatStream.StreamAsync` is the async iterator: it enumerates `GetStreamingResponseAsync` and yields each nonempty text update, while `Program.cs` writes those updates with `TypedResults.ServerSentEvents`. There is no application queue or independent producer task. Awaited HTTP writes already provide flow control; SDK and network buffers still exist.

Cancellation is forwarded from the start, and async enumeration is disposed on interruption, awaiting provider cleanup even before the first text. Request cancellation and provider failures propagate without a `completed` event. Clip 3 demonstrates cancellation explicitly.

## Provider selection

The dropdown starts on **Fake** and sends the provider **with every request**. The server has no default provider; every initiating request must supply its selection. Selection does not change a running stream or relabel its result.

Fake mode needs no credentials; it emits eight-character chunks, not model tokens. `StreamingChunkDelayMs` controls their spacing. Configure OpenAI before starting an OpenAI request, and restart after changing server configuration. Both dropdown choices remain available; selecting one does not check availability or call a provider.

For OpenAI, configure the shared user-secrets store:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project .\ResponseStreaming
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>" --project .\ResponseStreaming
```

OpenAI calls incur cost and retain SDK retries. Changing the dropdown makes no provider call. The fake pacing setting does not affect OpenAI. No timeout, output cap, or provider billing guarantee is demonstrated.

Both clients use `AddKeyedChatClient`; each endpoint resolves the supplied uppercase provider value directly. `GET /stream?message=...&provider=FAKE` and `GET /non-stream?message=...&provider=FAKE` require both `message` and `provider`. Omitting either returns HTTP 400 before either client is resolved.

## Client and next stage

The plain HTML page uses local Bootstrap and vanilla JavaScript. Its fixed dark theme matches the other Module 3 webpages for recording beside a dark console: neutral panels, off-white text, and readable status accents. Native `EventSource` reads `/stream?message=...&provider=FAKE`; `fetch` reads `/non-stream?message=...&provider=FAKE`. A named `completed` event confirms normal stream completion—not answer quality. Unexpected closure retains partial text without reconnecting. Browser measurements start on submission; received chunks are not tokens. Scalar remains at `/scalar/v1` for inspection.

Native `EventSource.onerror` exposes neither the HTTP status nor the response body. Use server logs and Scalar to inspect errors; a started SSE response cannot be replaced with ProblemDetails.

The request-streaming progression has two current steps with their retained clip numbers: **1 — direct streaming** here, then [3 — Streaming + backpressure + cancellation](../ResponseStreamingBackpressureCancellation/README.md). There is no separate Clip 2 project.
