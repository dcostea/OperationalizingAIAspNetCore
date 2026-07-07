# stress.ps1 — WebApiTimeoutRetryCircuitBreakerFallback demo script
# Teaches: Fallback + Circuit Breaker + Retry + Timeout (graceful degradation)
#
# Default appsettings:
#   FakeChatClient (primary):   Scenario=IntermittentServerError (fails on calls 1,2,3; succeeds on 4; ...)
#   FakeChatClientSecondary:    Scenario=None (always succeeds, downgraded-model template)
#   ResilientChatClient:        MaxRetryAttempts=2, AttemptTimeout=2s, FailureThreshold=1, BreakDuration=5s
#
# Pipeline (outermost -> innermost):
#   Fallback -> CircuitBreaker -> Retry -> Timeout -> primary FakeChatClient
#
# Key teaching point: THE CALLER ALWAYS RECEIVES 200 OK.
# The fallback cascade absorbs every transient failure and provides a degraded-but-working answer:
#   Tier 1 — cached last-known-good response  (same model, potentially stale)
#   Tier 2 — secondary (downgraded) model     (real-time, lower capability)
#   Tier 3 — static degraded message          (minimal guarantee, never a crash)
#
# /stats shows BOTH primary and secondary provider counters separately.
# Watch secondary.successfulCalls grow when the primary fails and Tier 2 activates.
#
# HOW TO RUN:
#   1. Start the API:  cd WebApiTimeoutRetryCircuitBreakerFallback; dotnet run
#   2. In a new terminal: cd WebApiTimeoutRetryCircuitBreakerFallback; ./stress.ps1

$base = "https://localhost:49378"
$chatBody = '{"message":"Hello, what is the weather today?"}'

# —— Preflight: verify the API is reachable ——————————————————————————————————
try {
  Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck -ErrorAction Stop | Out-Null
} catch {
  Write-Host "API not reachable at $base. Start the app first: cd WebApiTimeoutRetryCircuitBreakerFallback; dotnet run" -ForegroundColor Red
  exit 1
}

function Invoke-Chat {
  param([string]$Label)
  Write-Host "`n--- $Label ---"
  try {
$r = Invoke-RestMethod -Uri "$base/chat" -Method Post `
 -ContentType "application/json" -Body $chatBody -SkipCertificateCheck
Write-Host "200 OK  answer: $($r.answer)" -ForegroundColor Green
  }
  catch {
$code = $_.Exception.Response?.StatusCode.value__ ?? "ERR"
$body = $_.ErrorDetails.Message | ConvertFrom-Json -ErrorAction SilentlyContinue
Write-Host "$code  title: $($body.title)" -ForegroundColor Yellow
  }
}

function Show-Stats {
  Write-Host "`n--- /stats ---"
  $stats = Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck
  Write-Host "Primary:"   ; $stats.primary   | Format-List | Out-String | Write-Host
  Write-Host "Secondary:" ; $stats.secondary | Format-List | Out-String | Write-Host
}

# —— Demo 1: Fallback Tier 2 — secondary (downgraded) model ——————————————————
# The primary fails (retries exhausted), FailureThreshold=1 opens the circuit,
# cache is empty on a fresh start -> Tier 2 secondary model answers.
# The caller still gets 200 OK — the error never surfaces.
#
# OBSERVE in this terminal:
#   "200 OK  answer: [DOWNGRADED MODEL] Fallback answer to: ..."
#   <- the answer prefix reveals it came from the secondary provider, not the primary
#
# OBSERVE in the app console (Serilog):
#   [RETRY]              Attempt #N scheduled...   <- primary retrying
#   [CIRCUIT STATE: OPEN] Circuit opened for 5s...  <- breaker trips after 1st failure
#   [FALLBACK]           Triggered by: ...          <- fallback cascade starting
#   [FALLBACK: TIER 1]   Cache miss...              <- no cached answer yet
#   [FALLBACK: TIER 2]   Secondary model answered.  <- secondary takes over
#
# OBSERVE in /stats after this block:
#   primary.successfulCalls   == 0  (primary never succeeded)
#   primary.transientServerErrorCalls > 0  (primary was called and failed)
#   secondary.successfulCalls > 0   (secondary handled the fallback requests)
Write-Host "`n=== DEMO 1: Fallback -> Tier 2 secondary model (Scenario=IntermittentServerError) ===" -ForegroundColor Cyan
Invoke-Chat "Request 1 (primary retries exhausted -> circuit opens -> Tier 2 secondary answers)"
Invoke-Chat "Request 2 (circuit OPEN -> fail-fast -> Tier 2 secondary answers again)"
Show-Stats

# —— Demo 2: Circuit recovery + Fallback Tier 1 (cache) ——————————————————————
# After BreakDuration (5 s) the circuit goes HALF-OPEN and allows one probe.
# IntermittentServerError succeeds every 4th provider call: if the probe lands on
# call #4 (or 8, 12, ...) the circuit closes and the primary response warms the cache.
# The next primary failure then serves the CACHED response as Tier 1.
#
# OBSERVE in this terminal:
#   Request 3: "200 OK  answer: Fake answer to: ..."     <- primary answered (cache warmed)
#   Request 4: "200 OK  answer: [CACHED X.Xs ago] ..."  <- Tier 1 cache hit
#   Both are still 200 OK — the caller sees no difference.
#
# OBSERVE in the app console:
#   [CIRCUIT STATE: HALF-OPEN] Sending one probe request...
#   [CIRCUIT STATE: CLOSED]    Circuit closed - provider is healthy again
#   [FALLBACK: TIER 1]         Cache hit — serving cached last-known-good response
#
# OBSERVE in /stats:
#   primary.successfulCalls increased by 1 (the probe that closed the circuit)
#   secondary.successfulCalls unchanged   (Tier 2 was not needed this time)
Write-Host "`n=== DEMO 2: Circuit recovery, then Tier 1 cached fallback ===" -ForegroundColor Cyan
Write-Host "Waiting for break duration (5 s) to expire..." -ForegroundColor DarkGray
Start-Sleep -Seconds 6
Invoke-Chat "Request 3 (half-open probe — may succeed and close the circuit, warming the cache)"
Invoke-Chat "Request 4 (primary fails again -> Tier 1 CACHED response served)"
Show-Stats

# —— Demo 3: Happy path ———————————————————————————————————————————————————————
# Restart the app with Scenario=None: primary always succeeds, no fallback needed.
#
# OBSERVE in this terminal:  "200 OK  answer: Fake answer to: ..." (primary template, no prefix)
# OBSERVE in the app console: [OK] Chat request succeeded: ... (no [FALLBACK] lines at all)
# OBSERVE in /stats:          primary.successfulCalls grows; secondary.totalCalls stays 0
#
# Restart command: $env:FakeChatClient__Scenario="None"; dotnet run
# Write-Host "`n=== DEMO 3: Happy path (Scenario=None) ===" -ForegroundColor Green
# Invoke-Chat "Request 1 (should succeed from the primary)"
# Show-Stats