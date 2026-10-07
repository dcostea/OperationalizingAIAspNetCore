# 3 — Streaming + backpressure + cancellation

Module 3, Clip 3 (T05). Extend [1 — direct streaming](../ResponseStreaming/README.md) with a bounded channel and explicit cancellation: first observe producer waits, then close the browser connection and confirm request cancellation and producer cleanup. These are the two current request-streaming steps, retaining clip numbers 1 and 3; there is no separate Clip 2 project. Clip 1 already propagates cancellation safely.

## Run

```powershell
dotnet run --project .\ResponseStreamingBackpressureCancellation --launch-profile http
```

Open `http://localhost:5106`. The dropdown starts on **Fake**: no credentials or paid calls. The page labels configured timing while numbered server logs provide the observable timing evidence.

## Demonstrate in three steps

1. **Stream:** leave **Slow server-side consumer** off. Start the default prompt. Watch the answer grow and compare **First text** with **Elapsed**. The channel is still bounded; no extra consumer delay is added.
2. **Slow consumption:** switch it on and repeat. With the checked-in settings, the server delays 250 ms per chunk. `WRITE` and `READ` logs show channel occupancy snapshots such as `[███░] 3/4`. `[BACKPRESSURE request #1, wait #2]` identifies the second time a provider chunk had to wait during request 1. `PAUSED [████] 4/4` means the configured buffer is full. `RESUMED` with the same wait number means the waiting provider chunk entered after the consumer freed a slot; its snapshot may already be full again. Wait numbers do not identify every streamed chunk.
3. **Cancel:** cancel during a slow run. Partial text remains, and the browser timer and chunk count stop. In the console, `[STREAM #n] CANCEL REQUESTED` records request abortion; `[STREAM #n] CANCELLED — producer stopped` confirms producer cleanup completed. A stopped browser counter alone does not prove server work stopped.

The pipeline figure shows **configured** generation delay, buffer capacity, and consumer delay—not live queue occupancy. Times start when you submit; chunks count nonempty text events, not model tokens. The short event list records connection, first text, and the final outcome.

`[HTTP REQUEST #n]` identifies each stream. `COMPLETED` and `CANCELLED` distinguish normal completion from request cancellation. Provider failures still propagate without a final `completed` SSE event. This event signals stream completion, not answer quality.

### Cancellation is a normal stop

Cancel shows **Stopped** (stream stopped by you), keeps partial text, and freezes measurements. It is not an error or a completed answer. The endpoint handles `OperationCanceledException` only when the request was aborted, after producer cleanup. Genuine provider failures still surface as failures.

An already-started SSE response cannot become HTTP `ProblemDetails`, and a disconnected browser cannot receive another response. No cancellation endpoint or polling is needed. If Visual Studio is set to break whenever cancellation exceptions are *thrown*, it can still pause before the handler runs; continue execution, or disable break-on-thrown for that exception for the recording.

### Generation versus consumption

- `FakeChatClientOptions:LatencyMs` delays the initial fake response.
- `StreamingChunkDelayMs` spaces eight-character text chunks; these are not model tokens.
- `Streaming:ChannelCapacity` sets the maximum number of queued chunks; `Streaming:SlowConsumerDelayMs` sets the delay added per chunk when slow consumption is enabled.
- Keep the checked-in **50 ms generation delay** below the **250 ms consumer delay** to demonstrate backpressure. If the delays are equal, the two modes have similar delivery speeds and the channel may not fill.
- Configuration changes require an app restart. The checkbox affects the next request, not an existing or completed stream.

## Optional OpenAI

Choose **Fake** or **OpenAI** from the dropdown before Start; the choice is sent with every request. The server has no default provider; every initiating request must supply its selection. The finished answer keeps its provider label when you change the next selection.

Configure `OpenAI:ApiKey` and `OpenAI:ModelId` in the shared user-secrets store before starting an OpenAI request, then restart:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project .\ResponseStreamingBackpressureCancellation
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>" --project .\ResponseStreamingBackpressureCancellation
dotnet run --project .\ResponseStreamingBackpressureCancellation --launch-profile http
```

Real calls incur cost; output and generation speed vary. Fake pacing settings do not affect OpenAI. The SDK retains its default HTTP retries; the browser does not reconnect or replay an interrupted answer. Cancellation is forwarded, not a provider-side acknowledgement or billing refund. Select Fake in the dropdown to return to fake mode; do not clear shared credentials. Both choices remain available; selection alone makes no request. There is no settings or availability endpoint.

If OpenAI is selected and either setting is missing, empty, or whitespace, the API returns **503 ProblemDetails** before client resolution or SSE starts:

- **Title:** `OpenAI is not configured`
- **Detail:** `Configure OpenAI:ApiKey and OpenAI:ModelId on the server, then restart the app.`

To demonstrate this offline, leave those settings unconfigured and request OpenAI in Scalar: expect 503 and `[HTTP REQUEST #n] REJECTED — OpenAI is not configured`, with no provider call. Fake still works. This narrow check does not verify credentials, model access, or online provider availability.

## Implementation and boundaries

- `Program.cs` registers both providers lazily with `AddKeyedChatClient`, checks the explicit request selection and OpenAI configuration, then resolves only that client and executes `TypedResults.ServerSentEvents`. Missing required query parameters return HTTP 400; empty or unknown providers return `400 ProblemDetails`, before either client is resolved.
- `BoundedChatStream.cs` runs the provider producer and SSE consumer through `Channel<string>` with `FullMode.Wait`. Producer failures, including unrelated cancellation, reach the reader without a `completed` event. Request cancellation and early enumeration disposal cancel and await producer cleanup, including before any text arrives.
- The configured channel capacity is an item limit, not a byte limit. A chunk can also be held by the consumer and a pending producer write. SDK/network buffers and the browser's accumulated answer are separate; no deadline or total-output cap is demonstrated.
- Plain HTML, local Bootstrap CSS, and vanilla JavaScript; no frontend framework or build step. The fixed dark theme matches the other Module 3 webpages for recording beside a dark console: neutral panels, off-white text, and readable status accents. The compact half-screen layout keeps the answer visible beside activity, with a 1:2 split and independent scrolling. Phone-width screens stack the panels.
- Native `EventSource` handles SSE framing. There is no custom SSE parser. Text stays plain, and the answer follows new chunks unless you scroll back. `onerror` exposes neither the HTTP status nor the ProblemDetails body: the page gives an OpenAI configuration/server-log hint, without claiming a specific failure status or making a second probing request. Use server logs and Scalar to inspect errors.
- Completion, errors, and cancellation close the connection with no automatic reconnect. Interrupted output is never labelled complete. Server logs remain the evidence for producer waits and cancellation.

For terminal inspection, `curl.exe -N "http://localhost:5106/stream?message=Explain%20streaming&provider=Fake&slowConsumer=false"` streams without client buffering. `GET /stream` requires `message` and `provider=Fake|OpenAI`; provider matching is case-insensitive with no default. `slowConsumer` is optional and defaults to false. Press Ctrl+C to disconnect. Scalar remains available at `/scalar/v1`; the browser page demonstrates incremental delivery and cancellation.
