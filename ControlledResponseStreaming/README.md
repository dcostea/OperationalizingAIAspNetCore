# Controlled Response Streaming

This .NET 10 ASP.NET Core sample extends basic SSE streaming with three explicit operational controls: a maximum stream duration, a bounded buffer between the provider and the HTTP writer, and observable backpressure with a simulated slow consumer. It supports the course objective of managing streaming responses, cancellation, backpressure, and long-running AI requests.

## What the sample demonstrates

- Linked cancellation: the stream stops when the client disconnects **or** when `StreamingControlOptions.MaxStreamDuration` elapses, whichever comes first.
- A bounded `Channel<string>` (`BoundedChannelFullMode.Wait`) between the producer (fake provider updates) and the consumer (SSE writer). When the consumer is slow and the channel fills, the producer's `WriteAsync` awaits — that pause **is** the backpressure.
- A `slowConsumer=true` query flag adds `SlowConsumerDelayMs` per chunk so the backpressure becomes visible in the logs and the terminal.
- Structured logs distinguish the three outcomes: completed, deadline exceeded, and client disconnected — with first-provider-update latency, update count, and total duration.

The sample uses `FakeChatClient` with `StreamingChunkDelayMs` so chunk pacing is deterministic and every run is reproducible in a demo.

## Run the sample

```powershell
dotnet run --project ControlledResponseStreaming
```

Stream normally:

```powershell
curl.exe -N "http://localhost:5106/stream?message=Move%20forward%20five%20meters&slowConsumer=false"
```

Stream with a slow consumer to observe backpressure (chunks arrive at consumer pace, not producer pace):

```powershell
curl.exe -N "http://localhost:5106/stream?message=Move%20forward%20five%20meters%2C%20turn%20left%2C%20continue%20for%20ten%20meters%2C%20turn%20right%2C%20then%20stop%20at%20the%20gate&slowConsumer=true"
```

The `-N` option disables curl output buffering so each SSE event is visible as it arrives.

## Demonstration scenarios

1. **Completed stream**: run with `slowConsumer=false`; the log shows first-provider-update latency and total duration.
2. **Backpressure**: run with `slowConsumer=true`; total duration is dominated by the consumer delay, and the producer is throttled by the bounded channel rather than buffering everything in memory.
3. **Deadline**: lower `MaxStreamDuration` in `appsettings.json` (for example `00:00:02`) and stream with `slowConsumer=true`; the stream stops with a `max stream duration exceeded` warning.
4. **Client disconnect**: press `Ctrl+C` in curl mid-stream; the log shows `client disconnected` and the producer is cancelled through the linked token.

## Why these controls matter

Plain `IAsyncEnumerable` streaming already gives pull-based backpressure, but it has no application-level buffer limit or stream deadline. In production, a stalled consumer or a runaway generation can hold a connection and provider resources indefinitely. Bounding the buffer and the total duration converts those open-ended risks into explicit, observable limits.
