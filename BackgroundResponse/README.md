# Background AI Responses

This .NET 10 ASP.NET Core sample demonstrates a long-running AI operation that returns `202 Accepted` and is observed through a status endpoint. It supports the course objective of managing long-running requests without holding one inbound HTTP connection open for the entire model operation.

## What the sample demonstrates

1. `POST /background` starts a provider-managed background response.
2. The API stores the provider continuation token under a local job ID.
3. The API returns `202 Accepted` with `/background/{id}` as the status URL.
4. Each `GET /background/{id}` advances one polling step by sending the continuation token back to the provider.
5. The job is complete when the provider no longer returns a continuation token.

This differs from an in-process fire-and-forget task. The provider owns the long-running operation, while the API retains only the continuation state required to query it.

## Configure the provider

Store credentials with user secrets:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project BackgroundResponse/BackgroundResponse.csproj
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>" --project BackgroundResponse/BackgroundResponse.csproj
```

The APIs used for background responses and continuation tokens are experimental in the package version used by this sample.

## Run the sample

```powershell
dotnet run --project BackgroundResponse
```

Open `https://localhost:7013`, or start a job directly:

```powershell
curl.exe -k -X POST "https://localhost:7013/background?message=Explain%20how%20circuit%20breakers%20improve%20API%20reliability."
```

Use the returned ID to poll:

```powershell
curl.exe -k "https://localhost:7013/background/<id>"
```

The status is `InProgress` while a continuation token remains and `Completed` after the provider reports completion. Active status responses include `Retry-After: 1`.

## Operational boundaries

The `ConcurrentDictionary` makes dictionary access thread-safe, but it is deliberately only an in-memory teaching store:

- jobs are lost when the process restarts;
- jobs are not shared across multiple API instances;
- completed jobs are not expired or removed;
- no authentication associates a job with its creator;
- the client controls polling frequency;
- one process-local semaphore serializes polls for each job ID.

For a scaled deployment, continuation state belongs in a durable shared store. Polling for one job should be serialized or made idempotent, and completed jobs should have a retention policy.

## HTTP and cancellation behavior

`202 Accepted` means processing has started, not that the AI result is ready. The `Location` response points the client to the status resource.

Each start or poll call is still an ordinary HTTP request. If that request is canceled, its current provider operation receives the request cancellation token. This does not necessarily cancel the provider-managed background operation itself. The sample does not add retry policies or provider-error persistence.

A production implementation should also expose structured telemetry for:

- job creation and completion;
- poll count and polling interval;
- provider latency and errors per poll;
- abandoned, expired, and unknown job IDs;
- concurrent polling attempts;
- total time from acceptance to completion.
