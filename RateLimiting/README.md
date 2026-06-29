# Fake MEAI Rate Limit Sample

This sample is a complete **.NET 10 ASP.NET Core Web API** that demonstrates two different `429` sources:

1. **ASP.NET Core rate-limiting middleware** rejects requests before they reach the endpoint.
2. **FakeChatClientKit** provides a reusable fake chat client, and this sample configures it to return `429` on every fifth request.

It uses `IChatClient` from `Microsoft.Extensions.AI`, but the chat client behavior comes from reusable fake infrastructure so the sample works without a real LLM provider. [web:623][web:708]

## What is included

- reusable `FakeChatClientKit` infrastructure linked into the sample project
- `FakeChatClient` configured for the `RateLimited` scenario
- one `POST /ask` endpoint
- ASP.NET Core fixed-window rate limiting middleware
- `GET /stats` endpoint for counters
- a `k6` load script in `scripts/load-test.js`

## Behavior

### Middleware `429`

The ASP.NET Core rate limiter allows **8 requests every 10 seconds** for the `/ask` endpoint. Extra requests are rejected at the middleware layer with HTTP `429 Too Many Requests`. Built-in rate limiting in ASP.NET Core is configured with `AddRateLimiter(...)` and added to the pipeline with `UseRateLimiter()`. [web:681][web:706][web:661]

### Fake provider `429`

If a request gets through the middleware, the configured fake chat client still may throw an `HttpRequestException` with HTTP status code `429 Too Many Requests`:

- on every `5th` total call.

This lets you demonstrate that `429` can happen **both** at your API edge and in the downstream provider.

The reusable fake chat client kit is meant to support future demo projects too. This sample enables only one scenario:

- `RateLimited`

## Run the sample

```bash
dotnet restore
dotnet run
```

By default the app listens on the standard local ASP.NET Core URLs. If needed, force a fixed port:

```bash
dotnet run --urls http://localhost:5038
```

## Try it manually

```bash
curl -X POST http://localhost:5038/ask \
  -H "Content-Type: application/json" \
  -d '{"prompt":"Explain concurrency limits."}'
```

If you leave `prompt` empty in Scalar, the sample automatically uses:

```text
Tell me a joke.
```

Check counters:

```bash
curl http://localhost:5038/stats
```

## Run concurrent requests from Developer PowerShell in Visual Studio

For a repeatable local concurrency demo, use the PowerShell script in `scripts/Invoke-AskBurst.ps1`.

1. Start the sample in Visual Studio.
2. Open **Developer PowerShell** in Visual Studio.
3. From the repository root, run one of the following commands.

Run with defaults:

```powershell
.\FakeMeaiRateLimitSample\scripts\Invoke-AskBurst.ps1
```

Run with a custom request count:

```powershell
.\FakeMeaiRateLimitSample\scripts\Invoke-AskBurst.ps1 -Count 8
```

Run with a custom URL:

```powershell
.\FakeMeaiRateLimitSample\scripts\Invoke-AskBurst.ps1 -Url "https://localhost:49855/ask"
```

Run with all parameters:

```powershell
.\FakeMeaiRateLimitSample\scripts\Invoke-AskBurst.ps1 -Url "https://localhost:49855/ask" -Count 8 -Prompt "Tell me a joke."
```

What the script does:

- sends multiple `POST /ask` requests concurrently
- defaults the prompt to `Tell me a joke.`
- prints one result row per request in the terminal
- shows both the burst request number and the service request number

This is more reliable than clicking several Scalar tabs manually because it creates overlapping requests more consistently while still keeping the provider rule easy to explain.

## Run the load test with k6

Install `k6`, then run:

```bash
k6 run scripts/load-test.js
```

Or override the base URL:

```bash
BASE_URL=http://localhost:5038 k6 run scripts/load-test.js
```

The script ramps up virtual users and checks that responses are either `200` or `429`, which is exactly what we expect under controlled load. k6 is commonly used for repeatable local HTTP load tests, including POST-based API scenarios. [web:705][web:707][web:712]

## What to observe

- Some calls fail immediately because of the **ASP.NET Core middleware**.
- Some calls reach the endpoint and then fail because the **fake provider** returns `429` on every fifth service request.
- `/stats` shows totals so you can explain the difference between upstream rejection and downstream rejection.

When you run `Invoke-AskBurst.ps1`, the output is easiest to read like this:

- `Burst` is the request number inside the current script run.
- `Service` is the total request number seen by the fake provider since the app started.
- every `5th` `Service` request should show `RateLimited`.

Example:

- service requests `1-4` -> `Success`
- service request `5` -> `RateLimited`
- service requests `6-9` -> `Success`
- service request `10` -> `RateLimited`

If you run the script multiple times without restarting the app, `Service` keeps increasing because `FakeChatClient` is registered as a singleton and keeps its counters in memory.

For the cleanest classroom demo, restart the app before each burst so the provider request numbers start again at `1`.

## Teaching angle

This sample is useful because it proves a key lesson clearly:

- **not all `429`s come from the same place**, and [web:681]
- **middleware and provider resilience solve different problems**. [web:706]
