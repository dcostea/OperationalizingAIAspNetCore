# stress.ps1 — ResiliencyTimeoutRetry demo script
# Teaches: Retry + per-attempt Timeout inside the IChatClient pipeline
# (Polly retry + timeout strategies running inside MEAI chat-client middleware)
#
# SCENARIO MATRIX (configurable via appsettings.{scenario}.json or environment variables):
#
# 1. RandomServerError (appsettings.json — default)
#    Tests transient server errors: FakeChatClient returns HTTP 500 with 50% probability.
#    - Run:      dotnet run
#    - Behavior: Up to 3 attempts per request (original + 2 retries); succeeds if any attempt succeeds
#    - Lesson:   Retry absorbs transient faults; fallback after exhausting all retries
#
# 2. RequestTimeout (appsettings.RequestTimeout.json)
#    Tests server-side timeout response: FakeChatClient responds with HTTP 408.
#    - Run:      $env:FakeChatClient__Scenario="RequestTimeout"; dotnet run
#    - Behavior: Every call returns 408 (transient) → retried up to 3 times → 502 if all fail
#    - Lesson:   408 is transient, so retry catches it like a 500 error
#
# 3. NoResponse (appsettings.NoResponse.json)
#    Tests network failure: FakeChatClient returns status 0 (no HTTP response).
#    - Run:      $env:FakeChatClient__Scenario="NoResponse"; dotnet run
#    - Behavior: Every call fails with status 0 (transient) → retried up to 3 times → 502 if all fail
#    - Lesson:   Status 0 is transient, so retry catches network failures
#
# Pipeline (outermost → innermost): Retry → Timeout → FakeChatClient
#   Retry  wraps the Timeout layer, so each timed-out attempt is retried too.
#   Timeout bounds every individual provider call to 2 s.
#   RandomServerError(FailureProbability=1.0)/RequestTimeout/NoResponse fail each provider call, allowing retry to engage.
#
# HOW TO RUN:
#   1. Start the API (pick one scenario below):
#      - Default (RandomServerError):    cd ResiliencyTimeoutRetry; dotnet run
#      - RequestTimeout variant:         $env:FakeChatClient__Scenario="RequestTimeout"; cd ResiliencyTimeoutRetry; dotnet run
#      - NoResponse variant:             $env:FakeChatClient__Scenario="NoResponse"; cd ResiliencyTimeoutRetry; dotnet run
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
  Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck | Format-List
}

# —— Demo 1: Retry absorbs transient server errors ————————————————————————————
# RandomServerError + FailureProbability=0.5: each provider call has a 50% chance
# of returning HTTP 500 (transient, so retried). With MaxRetryAttempts=2 the pipeline
# makes up to 3 provider calls per logical request (original + 2 retries).
# A request recovers if ANY attempt succeeds; it produces 502 only if all 3 fail.
#
# OBSERVE in this terminal:
#   "200 OK  answer: ..."  <- at least one of the up-to-3 attempts succeeded
#   "502  title: The request failed - all retries exhausted."  <- all 3 attempts failed
#
# OBSERVE in the app console (Serilog):
#   [RETRY] Attempt #1 scheduled. Delay: 300ms. Reason: ...  <- Polly retry is firing
#   [RETRY] Attempt #2 scheduled. Delay: 600ms. Reason: ...  <- second retry (exponential)
#   [RETRIES EXHAUSTED] Chat request failed ...              <- all attempts failed
#   [OK] Chat request succeeded: ...                         <- recovery after a retry
#
# OBSERVE in /stats after the demo:
#   totalCalls      >> number of logical requests  <- proof that retries called the provider
#                                                     multiple times per logical request
#   successfulCalls  = number of logical requests that eventually got a 200
#   transientServerErrorCalls shows how many individual provider calls returned 500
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
#   [TIMEOUT] Timeout fired after 00:00:02.  <- fires on every attempt
#   [RETRY]   Attempt #N scheduled. ...      <- timeout is retried like a server error
#   [TIMEOUT] Chat request timed out after exhausting all retry attempts: ...
# OBSERVE in /stats: totalCalls == 3 per logical request (3 timeouts, 0 successes)
#
# Restart command: $env:FakeChatClient__Scenario="SlowResponse"; dotnet run
# Write-Host "`n=== DEMO 2: Timeout on every attempt -> retry -> 504 (Scenario=SlowResponse) ===" -ForegroundColor Yellow
# Invoke-Chat "Request 1 (timeout per attempt, retried, final 504)"
# Show-Stats

# —— Demo 3: Happy path ———————————————————————————————————————————————————————
# Restart with Scenario=None: no failures, no slow path, every call completes in ~100ms.
#
# OBSERVE in this terminal:  "200 OK  answer: ..." for every request, no delay
# OBSERVE in the app console: [OK] Chat request succeeded: ... (no [RETRY] lines)
# OBSERVE in /stats:          totalCalls == successfulCalls == number of logical requests
#
# Restart command: $env:FakeChatClient__Scenario="None"; dotnet run
# Write-Host "`n=== DEMO 3: Happy path (Scenario=None) ===" -ForegroundColor Green
# Invoke-Chat "Request 1 (should succeed first try)"
# Show-Stats
