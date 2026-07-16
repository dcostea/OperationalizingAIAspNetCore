# stress.ps1 — ResiliencyTimeout demo script
# Teaches: per-attempt timeout inside the IChatClient pipeline (Polly timeout strategy
# running inside MEAI chat-client middleware)
#
# SCENARIO MATRIX (configurable via appsettings.{scenario}.json or environment variables):
#
# 1. SlowResponse (appsettings.json — default)
#    Tests client-side latency timeout: FakeChatClient randomly sends slow responses
#    that exceed the timeout window.
#    - Run:      dotnet run
#    - Behavior: ~50% of calls exceed 2s AttemptTimeout → 504 Gateway Timeout
#    - Lesson:   Timeout bounds how long to wait for an answer
#
# 2. RequestTimeout (appsettings.RequestTimeout.json)
#    Tests server-side timeout response: FakeChatClient responds with HTTP 408 (Request Timeout).
#    - Run:      $env:FakeChatClient__Scenario="RequestTimeout"; dotnet run
#    - Behavior: Every call returns 408 → 504 Gateway Timeout (server says "I timed out")
#    - Lesson:   Distinguish server saying "I timed out" (408) vs. client timeout (slow latency)
#
# 3. NoResponse (appsettings.NoResponse.json)
#    Tests network failure: FakeChatClient returns status 0 (no HTTP response).
#    - Run:      $env:FakeChatClient__Scenario="NoResponse"; dotnet run
#    - Behavior: Every call fails with status 0 → 504 Gateway Timeout (connection lost)
#    - Lesson:   Timeout is also the circuit breaker for network failures
#
# HOW TO RUN:
#   1. Start the API (pick one scenario below):
#      - Default (SlowResponse):     cd ResiliencyTimeout; dotnet run
#      - RequestTimeout variant:     $env:FakeChatClient__Scenario="RequestTimeout"; cd ResiliencyTimeout; dotnet run
#      - NoResponse variant:         $env:FakeChatClient__Scenario="NoResponse"; cd ResiliencyTimeout; dotnet run
#   2. In a new terminal: cd ResiliencyTimeout; ./stress.ps1

$base = "https://localhost:49278"
$chatBody = '{"message":"Hello, what is the weather today?"}'

# —— Preflight: verify the API is reachable ————————————————————————————————————
try {
  Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck -ErrorAction Stop | Out-Null
} catch {
  Write-Host "API not reachable at $base. Start the app first: cd ResiliencyTimeout; dotnet run" -ForegroundColor Red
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

# —— Demo 1: Timeout fires on slow calls ——————————————————————————————————————
# FailureProbability=0.5: roughly half the calls take 3 s (slow path) and hit the
# 2 s timeout; the other half complete in ~100 ms (fast path). Send several requests
# to reliably observe at least one timeout alongside some successes.
#
# OBSERVE in this terminal:
#   "504  title: The request timed out..."  <- slow-path call exceeded AttemptTimeout
#   "200 OK  answer: ..."                   <- fast-path call completed within timeout
#   The ~50/50 split means you usually need 3-5 requests to see both outcomes.
#
# OBSERVE in the app console (Serilog):
#   [TIMEOUT] Timeout fired after ...      <- Polly OnTimeout callback in the middleware
#   [TIMEOUT] Chat request timed out: ...  <- endpoint caught TimeoutRejectedException
#   [OK]      Chat request succeeded: ...  <- fast-path call finished in time
#
# OBSERVE in /stats after the demo:
#   totalCalls       == number of provider calls actually made (both paths reach the provider)
#   successfulCalls  == fast-path calls that completed before the timeout
#   (totalCalls - successfulCalls) approximates how many timed out
#   inFlight         == 0 once all calls have settled
Write-Host "`n=== DEMO: Timeout (Scenario=SlowResponse, ~50% of calls time out) ===" -ForegroundColor Cyan
Write-Host "Sending 5 requests — expect a mix of 504 and 200 depending on the random slow path." -ForegroundColor DarkGray
1..5 | ForEach-Object {
  Invoke-Chat "Request $_ of 5"
}
Show-Stats

# —— Demo 2: Happy path ———————————————————————————————————————————————————————
# Restart the app with Scenario=None to eliminate all slowness.
# Every call completes in ~100 ms and the timeout never fires.
#
# OBSERVE in this terminal:  "200 OK  answer: ..." for every request
# OBSERVE in the app console: [OK] Chat request succeeded: ...
# OBSERVE in /stats:          totalCalls == successfulCalls, no timed-out calls
#
# Restart command: $env:FakeChatClient__Scenario="None"; dotnet run
# Write-Host "`n=== DEMO: Happy path (Scenario=None) ===" -ForegroundColor Green
# Invoke-Chat "Request 1 (should always succeed)"
# Invoke-Chat "Request 2 (should always succeed)"
