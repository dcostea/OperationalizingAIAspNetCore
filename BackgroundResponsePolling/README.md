# Background response polling

**Module 3, Clip 4 · T05:** submit provider-owned work without keeping the original HTTP request open.

This project demonstrates one delivery model:

1. `POST /background` starts a provider background response with `AllowBackgroundResponses = true`.
2. The API retains the opaque continuation token and selected provider.
3. The API returns **202 Accepted**, `{ id }`, and `Location: /background/{id}`.
4. The browser polls that Location until the response changes from `InProgress` to `Completed`.
5. When a check selects a completed result, the API removes its job state before serializing the final HTTP response.

**Stop polling** pauses future checks; it does not abort an in-flight check. **Resume polling** checks the same job without another POST. Neither action cancels provider work. A failed provider check retains the last continuation token for Resume.

Removal is an API-side state release, not confirmation that the browser received the answer. If the final response is lost, a later check returns **404** and the result can be lost. A check already in flight when another check removes the job can return **410**. The single webpage serializes checks; arbitrary concurrent polling clients are outside this demo's guarantees.

## Run

```powershell
dotnet run --project .\BackgroundResponsePolling --launch-profile http
```

Open **http://localhost:5099**. Scalar is available at **http://localhost:5099/scalar/v1**.

The dropdown initially selects **Fake**, but the API has **no default provider**: every POST requires an explicit `provider=Fake` or `provider=OpenAI`. Both choices are always visible; changing the dropdown makes no request. There is no settings or availability route. GET checks use the job's stored provider, not the current dropdown selection.

Fake needs no OpenAI configuration and becomes ready six seconds after submission, based on elapsed time rather than poll count. No worker task is created. OpenAI uses the Responses API background mode and incurs provider cost:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project .\BackgroundResponsePolling\BackgroundResponsePolling.csproj
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>" --project .\BackgroundResponsePolling\BackgroundResponsePolling.csproj
```

Missing `message` or `provider` returns **400**, including Development launches where minimal API binding throws. The exception handler preserves bad-request status codes and returns **500** for other exceptions before the response starts.

If either OpenAI setting is missing, empty, or whitespace, selecting OpenAI and submitting returns **503 ProblemDetails** before resolving a provider client: **OpenAI is not configured** — “Configure OpenAI:ApiKey and OpenAI:ModelId on the server, then restart the app.” This guard checks presence only, not credentials or model access.

## Demo

1. Submit with Fake.
2. Point out **202 Accepted**, the job ID, and the returned Location.
3. Show repeated `200 · InProgress` checks.
4. Stop polling, wait, then resume the same job.
5. Show `Completed`, the final answer arriving at once, and the `REMOVED` log.

The continuation token never reaches the browser. State is process-local and is lost on restart. This sample intentionally omits streaming, backpressure, durable storage, authentication, retries, and provider-job cancellation.
