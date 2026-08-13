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

Open `http://localhost:5012`, or start a job directly:

```powershell
curl.exe -X POST "http://localhost:5012/background?message=Explain%20how%20circuit%20breakers%20improve%20API%20reliability."
```

Use the returned ID to poll:

```powershell
curl.exe "http://localhost:5012/background/<id>"
```

The status is `InProgress` while a continuation token remains and `Completed` after the provider reports completion.

`202 Accepted` means processing has started, not that the AI result is ready. The `Location` response points the client to the status resource.

For teaching simplicity, jobs are stored in memory and are lost when the application restarts.
