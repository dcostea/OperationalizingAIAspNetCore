# Streaming background responses

**Module 3, Clip 4 · T05:** stop listening to provider-owned work and resume delivery from a retained continuation token.

This project demonstrates one delivery model in two complementary phases:

1. **Capture:** `POST /background` calls `CaptureContinuationTokenAsync`, which starts a provider response through `GetStreamingResponseAsync` with `AllowBackgroundResponses = true`.
2. The API reads initial provider updates only until it captures the first continuation token. It does not deliver those updates to the browser; an immediately completed response needs no token.
3. The API returns **202 Accepted** with an SSE Location.
4. **Resume and deliver:** the SSE endpoint calls `ResumeResponseStreamAsync`, which sends the saved `snapshot`, resumes provider updates from the retained token, and delivers new deltas.
5. A `completed` event reports normal provider-stream completion. After the API finishes writing/enumerating that SSE response, it releases the completed response state.

**Stop listening** closes only the current SSE connection. **Resume stream** calls the same resume-and-deliver phase again for the same response, using its latest retained provider state without another POST. Wait for the stopped request to release its provider stream before resuming.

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

1. Submit a prompt and show the API capture a continuation token before returning the **202 Accepted** SSE Location.
2. Connect to that Location and watch the resumed provider response arrive as SSE text updates.
3. Stop listening while text is arriving.
4. Wait, then reconnect to resume the same response from its latest retained token.
5. Show the snapshot restoring saved text before new deltas.
6. Follow `[HTTP REQUEST]`, `[SSE OPENED]`, `[PROVIDER RESUME]`, `[SSE STOPPED]`, `[HTTP REQUEST ENDED]`, and `[REMOVED]` in the console.

Continuation tokens remain API-owned and never reach the browser.
