# Controlled Response Streaming

This .NET 10 ASP.NET Core sample adds one concept to basic SSE streaming: bounded-channel backpressure between the provider and a slow consumer.

## What the sample demonstrates

- A bounded `Channel<string>` (`BoundedChannelFullMode.Wait`) between the producer (fake provider updates) and the consumer (SSE writer). When the consumer is slow and the channel fills, the producer's `WriteAsync` awaits — that pause **is** the backpressure.
- A `slowConsumer=true` query flag adds a fixed delay per chunk so the backpressure becomes visible in the logs and the terminal.

The sample uses `FakeChatClient` with `StreamingChunkDelayMs` so chunk pacing is deterministic and every run is reproducible in a demo.

## Run the sample

```powershell
dotnet run --project ControlledResponseStreaming
```

Open `http://localhost:5106`. The page uses local Bootstrap 5.3.8 CSS and native `EventSource`, matching the compact UI in `ResponseStreaming`. No credentials, external CDN, additional frontend library, or Bootstrap JavaScript bundle are needed. The Bootstrap license is included under `wwwroot\lib\bootstrap`.

You can also stream normally from a terminal:

```powershell
curl.exe -N "http://localhost:5106/stream?message=Move%20forward%20five%20meters&slowConsumer=false"
```

Stream with a slow consumer to observe backpressure (chunks arrive at consumer pace, not producer pace):

```powershell
curl.exe -N "http://localhost:5106/stream?message=Move%20forward%20five%20meters%2C%20turn%20left%2C%20continue%20for%20ten%20meters%2C%20turn%20right%2C%20then%20stop%20at%20the%20gate&slowConsumer=true"
```

The `-N` option disables curl output buffering so each SSE event is visible as it arrives.

## Demonstration scenarios

1. **Baseline**: leave **Simulate a slow consumer** cleared and select **Start streaming**. Watch Connecting → Connected → Streaming → Completed, alongside first-text latency, elapsed time, and received chunk count.
2. **Backpressure**: enable **Simulate a slow consumer**, then send the same prompt. The server's SSE writer waits 500 ms per chunk; the channel holds at most four queued chunks. Compare arrival times in **Stream activity** and watch the existing `[BACKPRESSURE] Channel full` logs to see when producer writes must wait. The page does not invent a live queue depth or infer producer waits from chunk timing.
3. **Cancellation**: select **Cancel stream** during a slow run. The browser closes the connection and preserves partial text. The request cancellation token flows to the channel operations, consumer delay, and fake provider. The prompt and mode switch are locked while streaming and restored on completion, cancellation, or error.

## Browser behavior

- **Stream activity** and **Response** share a 1:2 Bootstrap grid from 768 px upward, filling the remaining viewport height on laptop-sized screens. Each panel scrolls independently and follows new content unless you scroll back. Phones stack the panels; narrow or very short screens may need page scrolling.
- Metrics measure browser-observed delivery, not internal channel occupancy. **Chunks** counts non-empty SSE text events, not model tokens. Each activity row belongs to the same HTTP stream; these are not polling requests.
- Text is rendered as plain text, not HTML or Markdown. Live status announcements do not read every chunk aloud.
- After the channel drains and the producer completes successfully, the server emits one named `completed` event with an empty payload. Existing text events remain unchanged. Only this signal marks **Completed**; errors or unexpected connection closures show **Failed** or **Interrupted**, retaining any partial output.
- The client closes `EventSource` on completion, cancellation, and error, preventing automatic reconnects from silently starting another generation. There is no resume or automatic retry. `EventSource` does not expose HTTP error details to JavaScript; inspect the server logs for the cause.

## Why these controls matter

The bounded channel makes the buffer limit explicit. When the consumer falls behind, producer writes wait instead of allowing buffered chunks to grow without a limit.
