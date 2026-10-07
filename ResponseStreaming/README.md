# 1 — Streaming

Module 3, Clip 1 (T05). Forward text as it arrives instead of collecting the full answer.

## Run and demonstrate

```powershell
dotnet run --project .\ResponseStreaming --launch-profile http
```

Open `http://localhost:5098` beside the console. Start the default prompt. The compact half-screen layout keeps the answer visible; answer and activity scroll independently. Phone-width screens stack the panels.

- **Webpage:** the answer grows; compare **First text** with **Elapsed** and watch **Chunks**.
- **Console:** `[HTTP REQUEST #n] STREAM` begins the request; `[STREAM #n] COMPLETED` reports its text-chunk count.
- Choose **Fake** or **OpenAI** before Start. There is no slow-consumer switch or Cancel button in this first lesson.

`Program.cs` contains the local async iterator: enumerate `GetStreamingResponseAsync`, yield each nonempty text update, and write the response with `TypedResults.ServerSentEvents`. There is no application queue or independent producer task. Awaited HTTP writes already provide flow control; SDK and network buffers still exist.

Cancellation is forwarded from the start, and async enumeration is disposed on interruption, awaiting provider cleanup even before the first text. Only a request abort is treated as an expected stop; ordinary failures and unrelated provider cancellation still propagate without a `completed` event. Clip 3 demonstrates cancellation explicitly rather than making this first step unsafe.

## Provider selection

The dropdown starts on **Fake** and sends the provider **with every request**. The server has no default provider; every initiating request must supply its selection. Selection does not change a running stream or relabel its result.

Fake mode needs no credentials; it emits eight-character chunks, not model tokens. `StreamingChunkDelayMs` controls their spacing. Configure OpenAI before starting an OpenAI request, and restart after changing server configuration. Both dropdown choices remain available; selecting one does not check availability or call a provider.

For OpenAI, configure the shared user-secrets store:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project .\ResponseStreaming
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>" --project .\ResponseStreaming
```

OpenAI calls incur cost and retain SDK retries. Changing the dropdown makes no provider call. The fake pacing setting does not affect OpenAI. No timeout, output cap, or provider billing guarantee is demonstrated.

Both clients use `AddKeyedChatClient`; the endpoint resolves only the selected provider. `GET /stream?message=...&provider=Fake` requires both `message` and `provider`, accepting `Fake`/`OpenAI` case-insensitively. Omitting either returns HTTP 400 before either client is resolved. Empty or unknown provider choices return `400 ProblemDetails`.

If OpenAI is selected and either `OpenAI:ApiKey` or `OpenAI:ModelId` is missing, empty, or whitespace, the API returns **503 ProblemDetails** before client resolution or SSE starts:

- **Title:** `OpenAI is not configured`
- **Detail:** `Configure OpenAI:ApiKey and OpenAI:ModelId on the server, then restart the app.`

To demonstrate this offline, leave those settings unconfigured and request OpenAI in Scalar: expect 503 and `[HTTP REQUEST #n] REJECTED — OpenAI is not configured`, with no provider call. Fake still works. This narrow check does not verify credentials, model access, or online provider availability.

## Client and next stage

The plain HTML page uses local Bootstrap and vanilla JavaScript. Its fixed dark theme matches the other Module 3 webpages for recording beside a dark console: neutral panels, off-white text, and readable status accents. Native `EventSource` reads `/stream?message=...&provider=Fake`. A named `completed` event confirms normal stream completion—not answer quality. Unexpected closure retains partial text without reconnecting. Browser measurements start on submission; received chunks are not tokens. Scalar remains at `/scalar/v1` for inspection.

Native `EventSource.onerror` exposes neither the HTTP status nor the ProblemDetails body. The page therefore gives an OpenAI configuration/server-log hint without claiming a specific failure status or making a second probing request. Use server logs and Scalar to inspect errors; a started SSE response cannot be replaced with ProblemDetails.

The request-streaming progression has two current steps with their retained clip numbers: **1 — direct streaming** here, then [3 — Streaming + backpressure + cancellation](../ResponseStreamingBackpressureCancellation/README.md). There is no separate Clip 2 project.
