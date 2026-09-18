# Streaming AI Responses

This .NET 10 ASP.NET Core sample provides the baseline for streaming an AI response to an HTTP client with Server-Sent Events (SSE). It focuses on incremental delivery and caller cancellation before the controlled-streaming sample adds deadlines and bounded buffering.

## What the sample demonstrates

- `IChatClient.GetStreamingResponseAsync` produces response updates as the model generates them.
- `TypedResults.ServerSentEvents` writes each non-empty update as an SSE `message` event.
- A named `completed` event marks normal completion, rather than treating every closed connection as success.
- The endpoint's `CancellationToken` flows into the chat client call.
- Disconnecting the HTTP client propagates cancellation to the in-progress enumeration and provider operation.

The endpoint supplies an `IAsyncEnumerable<SseItem<string>>`. Text events keep their original string payloads; the final `completed` event has an empty payload and is emitted only after normal enumeration, not on cancellation or failure. ASP.NET Core requests the next item only after processing the current item, providing natural pull-based backpressure through the asynchronous enumeration. This does not impose an application-level buffer limit or a maximum stream duration.

## Configure the provider

Store credentials with user secrets:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>"
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>"
```

## Run the sample

```powershell
dotnet run --project ResponseStreaming
```

Open `http://localhost:5099`, or call the endpoint directly:

```powershell
curl.exe -N "http://localhost:5099/stream?message=Move%20forward%20five%20meters%2C%20then%20turn%20left."
```

The `-N` option disables curl output buffering so each SSE event is visible as it arrives.

## Browser demonstration

The page uses local Bootstrap 5.3.8 CSS and plain JavaScript with the browser's native `EventSource`. It needs no CDN, Bootstrap JavaScript bundle, additional frontend library, or handwritten SSE parser. The Bootstrap license is included under `wwwroot\lib\bootstrap`.

1. Select **Start streaming**. The lifecycle moves from Request to Connect while the HTTP connection opens.
2. Watch **First text**, **Elapsed**, and **Chunks** as the first text arrives and the response grows below the controls. Times are measured in the browser from submission; chunks are non-empty SSE text events, **not model tokens**.
3. Watch the compact **Stream activity** log. Its `message` rows belong to one open HTTP response, not separate requests or polling calls.
4. Let the request finish. Only the server's `completed` event produces **Completed**. A failed connection or closure without that event produces **Failed** or **Interrupted** and preserves any partial text.
5. Start another request and select **Cancel stream** while it is running. The partial answer remains visible; a new request clears the previous answer and activity.

Controls and status retain the compact styling used by `BackgroundResponse`. Below them, **Stream activity** and **Response** sit side by side in a 1:2 Bootstrap grid from the medium breakpoint (768 px). They fill the remaining viewport height on laptop-sized screens, with independent scrolling inside each panel instead of a growing page. Both panels follow incoming content unless you scroll back to read earlier entries. Narrow or very short screens may require page scrolling; below 768 px the panels stack. Model text is appended as plain text, never interpreted as HTML or Markdown, and live status announcements avoid reading every chunk aloud.

The client closes `EventSource` on completion, cancellation, and error. It does not automatically reconnect, retry, or resume an interrupted generation: reconnecting to this GET endpoint would start another provider call. `EventSource` does not expose HTTP error details to JavaScript; inspect server logs for the cause instead of inventing a status code in the UI. A `completed` event confirms that the stream ended normally, not that the answer passed quality validation.

## Cancellation demonstration

In the browser, **Cancel stream** closes the `EventSource` connection. With curl, press `Ctrl+C` before the stream completes. The aborted HTTP request cancels the token passed to `GetStreamingResponseAsync`, allowing the provider client to stop work that no longer has a consumer. The page confirms the local connection was closed; it does not claim a provider-side cancellation acknowledgement or a billing refund.

This sample stops at basic streaming and caller cancellation. `ControlledResponseStreaming` adds one new concept: bounded-channel backpressure with a slow consumer.
