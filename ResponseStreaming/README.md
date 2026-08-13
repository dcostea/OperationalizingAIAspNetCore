# Streaming AI Responses

This .NET 10 ASP.NET Core sample provides the baseline for streaming an AI response to an HTTP client with Server-Sent Events (SSE). It focuses on incremental delivery and caller cancellation before the controlled-streaming sample adds deadlines and bounded buffering.

## What the sample demonstrates

- `IChatClient.GetStreamingResponseAsync` produces response updates as the model generates them.
- `TypedResults.ServerSentEvents` writes each non-empty update to the HTTP response immediately.
- The endpoint's `CancellationToken` flows into the agent call.
- Disconnecting the HTTP client cancels the in-progress enumeration and provider operation.

The endpoint returns an `IAsyncEnumerable<string>`. ASP.NET Core requests the next item only after processing the current item, providing natural pull-based backpressure through the asynchronous enumeration. This does not impose an application-level buffer limit or a maximum stream duration.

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

## Cancellation demonstration

Start a stream with curl, then press `Ctrl+C` before it completes. The aborted HTTP request cancels the token passed to `GetStreamingResponseAsync`, stopping work that no longer has a consumer.

This sample stops at basic streaming and caller cancellation. `ControlledResponseStreaming` adds one new concept: bounded-channel backpressure with a slow consumer.
