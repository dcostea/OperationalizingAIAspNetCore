# ASP.NET Core Rate Limiting

## Course context

Module 2, Clip 1 starts the cost-control progression by bounding how many incoming requests can enter the API. Later clips avoid repeated work, reduce conversation history, select external context, and enforce a final weighted chat-token budget.

This .NET 10 sample teaches one progression:

1. Call an unprotected AI endpoint until the provider returns a `429 Too Many Requests` response.
2. Observe a badly behaved caller retry without a retry limit and amplify traffic to the provider.
3. Add ASP.NET Core rate-limiting middleware so excess requests are rejected before the endpoint and provider run.

The fake provider makes the behavior repeatable without a real LLM account.

## Endpoints

| Endpoint | Behavior |
| --- | --- |
| `POST /chat/unprotected` | Every HTTP request calls the provider. Provider quota failures return JSON with `source: provider`. |
| `POST /chat/protected` | Allows three requests in each ten-second window. Excess requests return JSON with `source: api` before the endpoint runs. |
| `GET /stats` | Shows how many requests reached the fake provider. |

## Run the lesson

Start the API:

```powershell
dotnet run --project RateLimiting
```

In another terminal, run:

```powershell
./RateLimiting/stress.ps1
```

The script has two short stages.

### 1. Unprotected endpoint

The caller retries until it receives a successful response. There is deliberately no maximum retry count:

```powershell
do {
	$succeeded = Invoke-Chat "/chat/unprotected"
} until ($succeeded)
```

Every attempt enters the endpoint and reaches the provider. A real client that immediately retries every 429 can therefore create unbounded traffic. Press `Ctrl+C` to interrupt the demonstration if necessary.

### 2. Protected endpoint

ASP.NET Core applies one shared fixed-window policy before executing `/chat/protected`:

- The first three requests run; requests four and five receive API-level 429 responses.
- API-level rejections include `Retry-After` when the limiter supplies retry metadata.
- `/stats` confirms API-level rejections did not call the provider.

## Configuration

```json
"RateLimiterOptions": {
  "PermitLimit": 3,
  "Window": "00:00:10",
  "QueueLimit": 0
}
```

`QueueLimit` is zero so the result is immediately visible rather than hidden by request queueing.

## Teaching boundary

This sample intentionally avoids outbound resiliency pipelines, distributed rate-limit stores, authentication, and caller partitioning. Its purpose is to make API-level throttling directly observable.
