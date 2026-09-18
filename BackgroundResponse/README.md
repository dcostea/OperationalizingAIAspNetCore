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

Open `http://localhost:5012` for the browser demonstration. Scalar remains available at `/scalar/v1` for individual API calls.

## Browser demonstration

1. Keep the default prompt and select **Start background request**. The submitting state lasts until the API replies; the demo does not invent a delay or percentage complete.
2. Observe **202 Accepted**, the job ID, the `Location` status URL, and the measured time to acceptance. These remain visible while the job is polled.
3. Follow the **HTTP activity** table. The compact controls and bounded log keep polling visible together on laptop screens; only the answer grows down the page. The log has a sticky header and follows new requests until you scroll back to inspect earlier ones. The browser follows the returned `Location`, waits one second after each completed check, and never overlaps its polling requests. A poll can return **HTTP 200** with **InProgress**: the check succeeded, but the answer is not ready.
4. On **Completed**, polling stops and the final answer appears as plain text. The table, elapsed time, and poll count remain available for narration.
5. Optionally select **Stop polling**, then **Resume polling**. Stopping prevents future checks; one already in flight may finish. It does **not** cancel provider work. Resume checks the same job without submitting another POST. Starting a new request creates a separate job and clears the displayed history, not the previous provider job.

Network and HTTP errors are shown explicitly. A failed status check does not mean the provider job failed; resume polling when appropriate. A `404` means the local job is unavailable, for example after restarting the API. A lost POST response leaves acceptance uncertain, so check the API before submitting again.

The interface uses locally served **Bootstrap 5.3.8 CSS** and plain `app.js`, with no Bootstrap JavaScript bundle, jQuery, icon pack, Markdown renderer, or frontend build step. The stylesheet and its MIT license are under `wwwroot\lib\bootstrap`; styling does not depend on a CDN during recording. Bootstrap provides the layout, cards, form controls, badges, table, and spinner. Small custom CSS bounds the activity/error areas and wraps answer text. Form labels, live status announcements, keyboard-scrollable activity, and responsive layout keep the same demo usable with a keyboard or a small screen.

The browser deliberately shows polling rather than streamed tokens. The provider continuation token stays inside the API; the browser only needs the job ID and status URL. Use one page per demo job. Refreshing stops the page's polling and clears its displayed activity, but does not cancel the provider operation.

## Direct API calls

Start a job directly:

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
