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

Open `http://localhost:5106`. The minimal page uses `EventSource` and provides a slow-consumer simulation toggle.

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

1. **Baseline**: leave slow-consumer simulation cleared and select **Stream**.
2. **Backpressure**: select **Simulate a slow consumer**, then select **Stream**. The channel fills and the producer waits for capacity.

## Why these controls matter

The bounded channel makes the buffer limit explicit. When the consumer falls behind, producer writes wait instead of allowing buffered chunks to grow without a limit.
