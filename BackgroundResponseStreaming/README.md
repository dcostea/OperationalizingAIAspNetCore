# Streaming background responses

**Module 3, Clip 4 · T05:** stop listening to provider-owned work and resume delivery from a retained continuation token.

This project demonstrates one delivery model:

1. `POST /background` calls `GetStreamingResponseAsync` with `AllowBackgroundResponses = true` to create a streaming provider response.
2. The API saves the first continuation token and returns **202 Accepted** with an SSE Location.
3. `GET /background/{id}/stream` resumes from that continuation token.
4. Each connection starts with a `snapshot` event that replaces the browser's saved text, then sends new deltas.
5. A `completed` event reports normal provider-stream completion. After the API finishes writing/enumerating that SSE response, it releases the completed job state.

**Stop listening** closes only the current SSE connection. **Resume stream** reconnects to the same job and continuation token without another POST. Wait for the stopped request to release its provider stream before resuming.

State release and the `COMPLETED`/`REMOVED` logs are API-side events, not browser acknowledgements.

## Run

```powershell
dotnet run --project .\BackgroundResponseStreaming --launch-profile http
```

Open **http://localhost:5100**. Scalar is available at **http://localhost:5100/scalar/v1**.

The sample uses OpenAI's Responses API background streaming support and incurs provider cost:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project .\BackgroundResponseStreaming\BackgroundResponseStreaming.csproj
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>" --project .\BackgroundResponseStreaming\BackgroundResponseStreaming.csproj
```

## Demo

1. Submit a prompt and show the **202 Accepted** SSE Location.
2. Watch text updates arrive.
3. Stop listening while text is arriving.
4. Wait, then resume the same job.
5. Show the snapshot restoring saved text before new deltas.
6. Follow `CONTINUATION TOKEN SAVED`, `RESUME DELIVERY`, `DELIVERY STOPPED`, `PROVIDER RESPONSE COMPLETED`, and `REMOVED` in the console.

The provider continuation token never reaches the browser.
