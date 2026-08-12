# stress.ps1 — ResiliencyTimeoutRetry demo script
# Teaches: Retry + per-attempt Timeout inside the IChatClient pipeline
# (Polly retry + timeout strategies running inside MEAI chat-client middleware)
#
# SCENARIO MATRIX (configurable via environment variables):
#
# 1. RandomServerError (appsettings.json — default)
#    Tests transient server errors: FakeChatClient returns HTTP 500 with 50% probability.
#    - Run:      dotnet run
#    - Behavior: Up to 3 attempts per request (original + 2 retries); succeeds if any attempt succeeds
#    - Lesson:   Retry absorbs transient faults; fallback after exhausting all retries
#
# 2. ServiceUnavailable
#    Tests the focused fake-provider unavailable response: HTTP 503.
#    - Run:      $env:FakeChatClientOptions__Scenario="ServiceUnavailable"; dotnet run
#    - Behavior: Every provider call returns HTTP 503 → retried up to 3 times → final 503 if all fail
#    - Lesson:   The sample treats provider 503 as transient and bounds the retries
#
# Pipeline (outermost → innermost): Retry → Timeout → FakeChatClient
#   Retry  wraps the Timeout layer, so each timed-out attempt is retried too.
#   Timeout bounds every individual provider call to 2 s.
#   RandomServerError(Randomness=1.0), SlowResponse, and ServiceUnavailable fail each provider call,
#   allowing retry to engage deterministically.
#
# HOW TO RUN:
#   1. Start the API (pick one scenario below):
#      - Default (RandomServerError):    cd ResiliencyTimeoutRetry; dotnet run
#      - Exhaust retries deterministically: $env:FakeChatClientOptions__Randomness="1"; cd ResiliencyTimeoutRetry; dotnet run
#      - ServiceUnavailable variant:                $env:FakeChatClientOptions__Scenario="ServiceUnavailable"; cd ResiliencyTimeoutRetry; dotnet run
#   2. In a new terminal: cd ResiliencyTimeoutRetry; ./stress.ps1

$base = "https://localhost:49280"
$chatBody = '{"message":"Hello, what is the weather today?"}'

# —— Preflight: verify the API is reachable ————————————————————————————————————
try {
  Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck -ErrorAction Stop | Out-Null
} catch {
  Write-Host "API not reachable at $base. Start the app first: cd ResiliencyTimeoutRetry; dotnet run" -ForegroundColor Red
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

# —— Demo 1: Retry absorbs transient server errors ————————————————————————————
# RandomServerError + Randomness=0.5: each provider call has a 50% chance
# of returning HTTP 500 (transient, so retried). With MaxRetryAttempts=2 the pipeline
# makes up to 3 provider calls per logical request (original + 2 retries).
# A request recovers if ANY attempt succeeds; it returns the final provider status only if all 3 fail.
#
# OBSERVE in this terminal:
#   "[200 OK]  answer: ..."  <- at least one of the up-to-3 attempts succeeded
#   "500  title: The AI provider returned an error response."  <- all 3 attempts failed
#
# OBSERVE in the app console (Serilog):
#   [RETRY] Attempt #1 in 300 ms — ...  <- Polly retry is firing
#   [RETRY] Attempt #2 in 600 ms — ...  <- second retry (exponential)
#   [RETRIES EXHAUSTED] Chat request failed ...              <- all attempts failed
#   [OK] Chat request succeeded: ...                         <- recovery after a retry
#
# OBSERVE in /stats after the demo:
#   totalCalls      >> number of logical requests  <- proof that retries called the provider
#                                                     multiple times per logical request
#   successfulCalls  = individual provider calls that returned successfully
#   failedCalls      = individual provider calls that failed before returning a response
Write-Host "`n=== DEMO 1: Retry (Scenario=RandomServerError, 50% failure per call) ===" -ForegroundColor Cyan
Write-Host "Sending 4 requests — each may take up to 3 provider calls (original + 2 retries)." -ForegroundColor DarkGray
1..4 | ForEach-Object {
  Invoke-Chat "Request $_ of 4"
}
Show-Stats

# —— Demo 2: Timeout on every attempt -> retry -> final 504 ———————————————————
# Restart the app with Scenario=SlowResponse (SlowLatencyMs=10s > AttemptTimeout=2s).
# Every provider attempt times out; the retry layer retries timed-out calls too
# (Polly's TimeoutRejectedException is handled by the retry predicate).
# All 3 attempts time out -> 504.
#
# OBSERVE in this terminal:  "504  title: The request timed out..."
# OBSERVE in the app console:
#   [TIMEOUT] Provider attempt exceeded 00:00:02.  <- fires on every attempt
#   [RETRY]   Attempt #N...      <- timeout is retried like a server error
#   [TIMEOUT] Chat request timed out after exhausting all retry attempts: ...
# OBSERVE in /stats: totalCalls == 3 per logical request; successfulCalls and failedCalls
#                    remain 0 because each provider attempt is cancelled by the timeout
#
# Restart command: $env:FakeChatClientOptions__Scenario="SlowResponse"; dotnet run
# Write-Host "`n=== DEMO 2: Timeout on every attempt -> retry -> 504 (Scenario=SlowResponse) ===" -ForegroundColor Yellow
# Invoke-Chat "Request 1 (timeout per attempt, retried, final 504)"
# Show-Stats

# —— Demo 3: Happy path ———————————————————————————————————————————————————————
# Restart with Scenario=None: no failures, no slow path, every call completes in ~100ms.
#
# OBSERVE in this terminal:  "[200 OK]  answer: ..." for every request, no delay
# OBSERVE in the app console: [OK] Chat request succeeded: ... (no [RETRY] lines)
# OBSERVE in /stats:          totalCalls == successfulCalls == number of logical requests
#
# Restart command: $env:FakeChatClientOptions__Scenario="None"; dotnet run
# Write-Host "`n=== DEMO 3: Happy path (Scenario=None) ===" -ForegroundColor Green
# Invoke-Chat "Request 1 (should succeed first try)"
# Show-Stats

# RESET:
#   Stop and restart the API to reset process-local counters.
#   Remove-Item Env:FakeChatClientOptions__Scenario -ErrorAction SilentlyContinue
#   Remove-Item Env:FakeChatClientOptions__Randomness -ErrorAction SilentlyContinue

