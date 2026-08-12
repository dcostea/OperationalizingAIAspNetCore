# Module 1 deterministic recording runbook

Use a fresh PowerShell terminal for each block, or remove the listed environment variables before changing demonstrations. Start only one project at a time.

## Reading the logs

- `[HTTP REQUEST 1]` identifies one incoming call to `/chat`.
- The fake provider's `totalCalls` counter identifies attempts made against that client instance.
- Retries create additional provider calls while remaining inside the same HTTP request.
- The secondary provider has its own provider-call counter because it is a separate client instance.
- `totalCalls` can therefore be greater than the number of HTTP requests.

## Clip 1: operational differences and unprotected endpoints

### Real provider baseline

```powershell
cd WebApiBasic
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>"
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>"
dotnet run
```

Call `POST https://localhost:49274/chat`. This demonstrates the raw provider-backed `IChatClient`; real-provider failures are not deterministic.

### Deterministic unprotected failure

```powershell
cd NoResiliency
$env:FakeChatClientOptions__Scenario="RandomServerError"
$env:FakeChatClientOptions__Randomness="1"
dotnet run
```

Every call to `POST https://localhost:49282/chat` returns a provider `500`. There is no retry, circuit breaker, or fallback.

## Clip 2: timeout

```powershell
cd ResiliencyTimeout
$env:FakeChatClientOptions__Scenario="SlowResponse"
dotnet run
```

In another terminal:

```powershell
cd ResiliencyTimeout
./stress.ps1
```

Every provider call takes longer than the two-second attempt timeout, so every logical request returns `504`. `/stats` shows provider calls recorded as failed.

## Clip 2: retry

### Deterministic exhausted retries

```powershell
cd ResiliencyTimeoutRetry
$env:FakeChatClientOptions__Scenario="RandomServerError"
$env:FakeChatClientOptions__Randomness="1"
dotnet run
```

Run `./stress.ps1` in another terminal. Each logical request makes three provider calls: the original call plus two retries. All calls fail.

### Deterministic retry recovery

Use the default `RandomServerError` configuration for an exploratory recovery demonstration. Because random output is unsuitable for a scripted take, the exact first-failure-then-success sequence is covered by `Retry_TransientProviderFailureIsRetriedAndCanRecover` in `SharedBehavior.Tests`.

## Clip 2: circuit breaker

### Deterministic open circuit

```powershell
cd ResiliencyTimeoutRetryCircuitBreaker
$env:FakeChatClientOptions__Scenario="RandomServerError"
$env:FakeChatClientOptions__Randomness="1"
dotnet run
```

In another terminal:

```powershell
cd ResiliencyTimeoutRetryCircuitBreaker
./stress.ps1
```

The provider always fails. Each exhausted logical request contributes one breaker sample; after three failed logical requests, later requests receive a local `503` without increasing the fake provider's `totalCalls`.

### Exploratory recovery sequence

Restart without overrides to use `CyclicServerError`. Run the full script. The provider succeeds every fourth call, so a half-open probe may close or reopen the circuit depending on its provider-call slot.

## Clip 3: fallback and graceful degradation

### Deterministic Tier 2 secondary response

```powershell
cd ResiliencyTimeoutRetryCircuitBreakerFallback
$env:FakeChatClientOptions__Scenario="RandomServerError"
$env:FakeChatClientOptions__Randomness="1"
$env:FakeChatClientOptionsSecondary__Scenario="None"
dotnet run
```

The primary always fails, the cache starts empty, and the secondary always succeeds. The caller receives `200` with the downgraded-model prefix.

### Deterministic Tier 3 static response

```powershell
cd ResiliencyTimeoutRetryCircuitBreakerFallback
$env:FakeChatClientOptions__Scenario="RandomServerError"
$env:FakeChatClientOptions__Randomness="1"
$env:FakeChatClientOptionsSecondary__Scenario="RandomServerError"
$env:FakeChatClientOptionsSecondary__Randomness="1"
dotnet run
```

Both providers always fail. The caller still receives `200` with the configured static degraded message.

### Exploratory Tier 1 cached response and circuit recovery

Restart without overrides and run `./stress.ps1`. The default cyclic primary can recover and warm the prompt cache; a later failure for the same prompt returns the cached response. Follow the script's wait and request sequence without restarting, because the cache and circuit state are in memory.

## Reset overrides

```powershell
Remove-Item Env:FakeChatClientOptions__Scenario -ErrorAction SilentlyContinue
Remove-Item Env:FakeChatClientOptions__Randomness -ErrorAction SilentlyContinue
Remove-Item Env:FakeChatClientOptionsSecondary__Scenario -ErrorAction SilentlyContinue
Remove-Item Env:FakeChatClientOptionsSecondary__Randomness -ErrorAction SilentlyContinue
```

## Pre-recording validation

```powershell
dotnet build OperationalizingAIAspNetCore.slnx
dotnet test SharedBehavior.Tests/SharedBehavior.Tests.csproj
```
