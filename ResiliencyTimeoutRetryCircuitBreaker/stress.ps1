# stress.ps1 — ResiliencyTimeoutRetryCircuitBreaker demo script
# Teaches: Circuit Breaker + Retry + per-attempt Timeout inside the IChatClient pipeline
# (Polly circuit-breaker + retry + timeout strategies running inside MEAI chat-client middleware)
#
# SCENARIO MATRIX (configurable via environment variables):
#
# 1. CyclicServerError (appsettings.json — default)
#    Fails on every call where providerCallNumber % CyclicInterval != 0 (calls 1,2,3 fail; 4 succeeds; ...).
#    - Run:      dotnet run
#    - Behavior: ~75% failure rate quickly crosses the 50% ratio threshold (>= 3 calls sampled) -> breaker opens
#    - Lesson:   Circuit breaker fails fast once a provider is consistently unhealthy
#
# 2. RandomServerError
#    Tests random transient server errors: FakeChatClient returns HTTP 500 with a configurable probability.
#    - Run:      $env:FakeChatClientOptions__Scenario="RandomServerError"; $env:FakeChatClientOptions__Randomness="1"; dotnet run
#    - Behavior: every provider call fails -> retries exhausted -> breaker opens after 3 failed logical requests
#
# 3. ServiceUnavailable
#    Tests the focused fake-provider unavailable response: HTTP 503.
#    - Run:      $env:FakeChatClientOptions__Scenario="ServiceUnavailable"; dotnet run
#    - Behavior: every provider call returns HTTP 503 (transient) -> retried, then the breaker opens
#    - Lesson:   Persistent provider unavailability contributes to the circuit-breaker failure ratio
#
# Pipeline (outermost -> innermost): CircuitBreaker -> Retry -> Timeout -> FakeChatClient
# The breaker is RATIO-based (Polly-native): it opens once >= MinimumThroughput logical request outcomes were sampled in
# the last SamplingDuration and >= FailureRatio of them failed. Defaults: FailureRatio=0.5,
# SamplingDuration=10s, MinimumThroughput=3, BreakDuration=5s.
#
# HOW TO RUN:
#   1. Start the API (pick one scenario below):
#      - Default (CyclicServerError):        cd ResiliencyTimeoutRetryCircuitBreaker; dotnet run
#      - Always-failing provider:            $env:FakeChatClientOptions__Scenario="RandomServerError"; $env:FakeChatClientOptions__Randomness="1"; cd ResiliencyTimeoutRetryCircuitBreaker; dotnet run
#      - ServiceUnavailable variant:          $env:FakeChatClientOptions__Scenario="ServiceUnavailable"; cd ResiliencyTimeoutRetryCircuitBreaker; dotnet run
#   2. In a new terminal: cd ResiliencyTimeoutRetryCircuitBreaker; ./stress.ps1

$base = "https://localhost:49276"
$chatBody = '{"message":"Hello, what is the weather today?"}'

# —— Preflight: verify the API is reachable ————————————————————————————————————
try {
  Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck -ErrorAction Stop | Out-Null
} catch {
  Write-Host "API not reachable at $base. Start the app first: cd ResiliencyTimeoutRetryCircuitBreaker; dotnet run" -ForegroundColor Red
  exit 1
}

function Invoke-Chat {
  param([string]$Label)
  Write-Host "`n--- $Label ---"
  try {
	$r = Invoke-RestMethod -Uri "$base/chat" -Method Post `
	  -ContentType "application/json" -Body $chatBody -SkipCertificateCheck
	Write-Host "[200 OK]  answer: $($r.answer)" -ForegroundColor Green
  }
  catch {
	$code = $_.Exception.Response?.StatusCode.value__ ?? "ERR"
	$body = $_.ErrorDetails.Message | ConvertFrom-Json -ErrorAction SilentlyContinue
	Write-Host "[$code]  title: $($body.title)" -ForegroundColor Yellow
  }
}

function Show-Stats {
  Write-Host "`n--- /stats ---"
  Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck | Format-List
}

# —— Demo: Retry absorbs a transient failure, then the breaker trips —————————————
# CyclicServerError fails on calls 1,2,3 (of 4) and succeeds on call 4. Retry can
# turn a logical request into multiple provider calls, but the outer breaker samples
# only the final logical-request outcome after retries finish.
#
# OBSERVE in this terminal:
#   "[200 OK]  answer: ..."                                              <- one of the 3 attempts landed on a success
#   "500  title: The AI provider returned an error."                     <- all 3 attempts failed
#   "503  title: The local circuit breaker rejected the request ..."     <- breaker is OPEN, provider not called
#
# OBSERVE in the app console (Serilog):
#   [RETRY] [500 Internal Server Error] Scheduling retry #1 in 300 ms — ...
#   [CIRCUIT OPEN] Failure threshold exceeded — retry in 5 s.
#   [CIRCUIT OPEN] [503 Service Unavailable] Circuit open: provider calls are paused. Retry later.
#
# OBSERVE in /stats after the demo:
#   totalCalls stops growing once the breaker opens — the provider is no longer called
Write-Host "`n=== DEMO 1: Retry, then Circuit Breaker trips (Scenario=CyclicServerError) ===" -ForegroundColor Cyan
Write-Host "Sending 6 requests — expect an early success/failure mix, then fail-fast 503s once the breaker opens." -ForegroundColor DarkGray
1..6 | ForEach-Object {
  Invoke-Chat "Request $_ of 6"
}
Show-Stats

# —— Demo: Half-open recovery probe ——————————————————————————————————————————
# After BreakDuration (5 s) the circuit transitions to HALF-OPEN and allows one probe.
# CyclicServerError succeeds every 4th provider call, so the probe may or may not land
# on a success slot — this is a teaching illustration of the transition, not a guarantee.
#
# OBSERVE in the app console:
#   [CIRCUIT HALF-OPEN] Testing provider health with one probe.
#   [CIRCUIT CLOSE] Probe succeeded — provider calls resumed.     <- if the probe succeeds
#   [CIRCUIT OPEN] Failure threshold exceeded — retry in 5 s.     <- if the probe fails, breaker re-opens
Write-Host "`n=== DEMO 2: Half-open recovery probe ===" -ForegroundColor Cyan
Write-Host "Waiting for break duration (5 s) to expire..." -ForegroundColor DarkGray
Start-Sleep -Seconds 6
Invoke-Chat "Recovery probe (circuit is half-open; one probe request is allowed)"
Show-Stats

# —— Demo: Timeout contributing to the circuit's failure ratio ———————————————————
# Restart the app with Scenario=SlowResponse (SlowLatencyMs > AttemptTimeout=2s).
# Every provider attempt times out; the final TimeoutRejectedException counts as one
# failed logical request for the circuit breaker, just like an exhausted provider error.
#
# OBSERVE in the app console:
#   [TIMEOUT] [504 Gateway Timeout] Provider attempt timed out after 2 s.
#   [RETRY]   [504 Gateway Timeout] Scheduling retry #N...
#   [CIRCUIT OPEN] Failure threshold exceeded — retry in 5 s.
#
# Restart command: $env:FakeChatClientOptions__Scenario="SlowResponse"; dotnet run
# Write-Host "`n=== DEMO 3: Timeout drives the circuit open (Scenario=SlowResponse) ===" -ForegroundColor Yellow
# RESET:
#   Stop and restart the API to reset process-local provider counters and circuit state.
#   Remove-Item Env:FakeChatClientOptions__Scenario -ErrorAction SilentlyContinue
#   Remove-Item Env:FakeChatClientOptions__Randomness -ErrorAction SilentlyContinue
# Send at least three logical requests within SamplingDuration to reach minimum throughput.
# Because each exhausted request takes about 6.9 seconds, use concurrent requests or increase
# SamplingDuration for this optional slow-response demonstration.
# Show-Stats

