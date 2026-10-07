# Streaming background responses

**Module 3, Clip 4 · T05:** stop listening to provider-owned work and resume delivery from a retained checkpoint.

This project demonstrates one delivery model:

1. `POST /background` calls `GetStreamingResponseAsync` with `AllowBackgroundResponses = true` to create a streaming provider response.
2. The API saves the first continuation checkpoint and returns **202 Accepted** with an SSE Location.
3. `GET /background/{id}/stream` resumes from that checkpoint.
4. Each connection starts with a `snapshot` event that replaces the browser's saved text, then sends new deltas.
5. A `completed` event reports normal provider-stream completion. After the API finishes writing/enumerating that SSE response, it releases the completed job state.

**Stop listening** closes only the current SSE connection. **Resume stream** reconnects to the same job and checkpoint without another POST. Interrupted delivery retains the last checkpoint and saved text; the listener gate waits for previous listener cleanup before allowing a resume.

State release and the `COMPLETED`/`REMOVED` logs are API-side events, not browser acknowledgements. If the final response or completion event is lost after state release, a later resume returns **404** and the remaining result can be lost. This sample does not retain completed jobs for redelivery.

## Run

```powershell
dotnet run --project .\BackgroundResponseStreaming --launch-profile http
```

Open **http://localhost:5100**. Scalar is available at **http://localhost:5100/scalar/v1**.

The dropdown initially selects **Fake**, but the API has **no default provider**: every POST requires an explicit `provider=Fake` or `provider=OpenAI`. Both choices are always visible; changing the dropdown makes no request. There is no settings or availability route. GET listeners use the job's stored provider, not the current dropdown selection.

Fake needs no OpenAI configuration and reveals a prepared answer over six seconds without a worker. Time continues while the browser is disconnected, so resuming does not restart generation. OpenAI uses the Responses API background streaming support and incurs provider cost:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project .\BackgroundResponseStreaming\BackgroundResponseStreaming.csproj
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>" --project .\BackgroundResponseStreaming\BackgroundResponseStreaming.csproj
```

Missing `message` or `provider` returns **400**, including Development launches where minimal API binding throws. The exception handler preserves bad-request status codes and returns **500** for other exceptions before the response starts.

If either OpenAI setting is missing, empty, or whitespace, selecting OpenAI and submitting returns **503 ProblemDetails** before resolving a provider client: **OpenAI is not configured** — “Configure OpenAI:ApiKey and OpenAI:ModelId on the server, then restart the app.” This guard checks presence only, not credentials or model access.

## Demo

1. Submit with Fake and show the **202 Accepted** SSE Location.
2. Watch text updates arrive.
3. Stop listening while text is arriving.
4. Wait, then resume the same job.
5. Show the snapshot restoring saved text before new deltas.
6. Match the `RESUME STREAM`, `LISTENING STOPPED`, `COMPLETED`, and `REMOVED` console logs.

The provider checkpoint never reaches the browser. State and accumulated snapshot text are process-local. This sample intentionally omits polling, channels, backpressure, durable storage, automatic reconnect, and provider-job cancellation.
