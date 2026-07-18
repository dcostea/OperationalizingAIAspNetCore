# WebApiBasic

## Course context

Module 1, Clip 1 real-provider baseline. The endpoint depends on the provider-agnostic `IChatClient` abstraction, but the registered client is a raw OpenAI-backed implementation with no resilience middleware.

Use `NoResiliency` for reproducible fake failures. Use this project to show that the same endpoint can call a real provider without taking a direct dependency on the vendor chat-client type.

## Configure user secrets

```powershell
cd WebApiBasic
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>"
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>"
```

Do not commit API keys to `appsettings.json`.

## Run

```powershell
dotnet run
```

The API listens on `https://localhost:49274` and opens Scalar at `/scalar`.

Missing configuration fails at startup with an explicit message naming `OpenAI:ApiKey` or `OpenAI:ModelId`.

## Call the endpoint

```powershell
Invoke-RestMethod https://localhost:49274/chat `
  -Method Post `
  -ContentType "application/json" `
  -Body '{"message":"Why are AI endpoints operationally different?"}' `
  -SkipCertificateCheck
```

## What to observe

- The endpoint depends on `IChatClient`, not `OpenAIClient`.
- The raw provider client is registered directly; no middleware wraps it.
- Provider latency, throttling, and transient errors reach this API without timeout, retry, circuit breaker, or fallback protection.
- Use the fake-provider samples for deterministic failure demonstrations; real-provider outcomes depend on the account, model, quota, and network.
