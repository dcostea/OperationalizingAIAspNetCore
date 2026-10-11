# Background response polling

**Module 3, Clip 4 · T05:** submit provider-owned work without keeping the original HTTP request open.

This project demonstrates one delivery model:

1. `POST /background` starts a provider background response with `AllowBackgroundResponses = true`.
2. If work remains, the API retains the opaque continuation token; an immediately completed response has no token.
3. The API returns **202 Accepted**, `{ id }`, and `Location: /background/{id}`.
4. The browser polls that Location until the response changes from `InProgress` to `Completed`.
5. When a check selects a completed result, the API removes its response state before serializing the final HTTP response.

**Stop polling** pauses future checks; it does not abort an in-flight check. **Resume polling** checks the same response without another POST. Neither action cancels provider work. A failed provider check retains the last continuation token for Resume.

Removal is an API-side state release, not confirmation that the browser received the answer. If the final response is lost, a later check returns **404** and the result can be lost. A check already in flight when another check removes the response can return **410**. The single webpage serializes checks; arbitrary concurrent polling clients are outside this demo's guarantees.

## Run

```powershell
dotnet run --project .\BackgroundResponsePolling --launch-profile http
```

Open **http://localhost:5099**. Scalar is available at **http://localhost:5099/scalar/v1**.

The sample uses OpenAI's Responses API background mode and incurs provider cost:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project .\BackgroundResponsePolling\BackgroundResponsePolling.csproj
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>" --project .\BackgroundResponsePolling\BackgroundResponsePolling.csproj
```

## Demo

1. Submit a prompt.
2. Point out **202 Accepted**, the response ID, and the returned Location.
3. Show repeated `200 · InProgress` checks.
4. Stop polling, wait, then resume the same response.
5. Show `Completed` and the final answer arriving at once.
6. Match each browser request to an `[HTTP]` completion log, then follow `[POLL]`, `[RESUME]`, `[IN PROGRESS]`, `[COMPLETED]`, and `[REMOVED]`.

The continuation token never reaches the browser.
