# NoResiliency

## Course context

Module 1, Clip 1 baseline. This API calls the shared `FakeChatClient` directly through `IChatClient`, with no timeout, retry, circuit breaker, or fallback.

The fake provider makes failures reproducible without consuming a real model quota. Compare this project with `WebApiBasic`, which uses a real OpenAI-backed `IChatClient` but has the same unprotected endpoint shape.

## Run

```powershell
cd NoResiliency
dotnet run
```

The API listens on `https://localhost:49282` and opens Scalar at `/scalar`.

## Call the endpoint

```powershell
Invoke-RestMethod https://localhost:49282/chat `
  -Method Post `
  -ContentType "application/json" `
  -Body '{"message":"Why are AI endpoints operationally different?"}' `
  -SkipCertificateCheck
```

The default `RandomServerError` scenario has `Randomness=0.5`, so calls can return either `200` or a provider `500`. Nothing retries or degrades the failure.

## Deterministic recording commands

Always fail:

```powershell
$env:FakeChatClientOptions__Randomness="1"
dotnet run
```

Always succeed:

```powershell
$env:FakeChatClientOptions__Scenario="None"
dotnet run
```

Remove the environment override or start a fresh terminal before switching demonstrations.

## What to observe

- The endpoint depends on `IChatClient`, not the fake provider type.
- Provider errors reach the endpoint immediately.
- There is no latency bound, retry, circuit state, or fallback response.
