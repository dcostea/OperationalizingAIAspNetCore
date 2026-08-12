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
#    - Behavior: all calls exceed 2s AttemptTimeout → [504 Gateway Timeout]
#    - Lesson:   Timeout bounds how long to wait for an answer
#
# 2. ServiceUnavailable (appsettings.ServiceUnavailable.json)
#    Tests the focused fake-provider unavailable response: HTTP 503.
#    - Run:      $env:FakeChatClientOptions__Scenario="ServiceUnavailable"; dotnet run
#    - Behavior: Every call fails immediately with provider HTTP 503; the timeout does not fire
#    - Lesson:   A provider response is distinct from the local timeout outcome
#
# HOW TO RUN:
#   1. Start the API (pick one scenario below):
#      - Default (SlowResponse):     cd ResiliencyTimeout; dotnet run
#      - ServiceUnavailable variant:         $env:FakeChatClientOptions__Scenario="ServiceUnavailable"; cd ResiliencyTimeout; dotnet run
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

# —— Demo 1: Timeout fires on slow calls ——————————————————————————————————————
# SlowLatencyMs=5000: all calls take 5 s (slow path) and hit the 2 s timeout.
# Send several requests to reliably observe timeouts.
#
# OBSERVE in this terminal:
#   "504  title: The request timed out..."  <- every call exceeds AttemptTimeout
#
# OBSERVE in the app console (Serilog):
#   [TIMEOUT] Provider attempt exceeded ...      <- Polly OnTimeout callback in the middleware
#   [TIMEOUT] Chat request timed out: ...  <- endpoint caught TimeoutRejectedException
#
# OBSERVE in /stats after the demo:
#   totalCalls       == number of provider calls actually made (all calls hit the provider)
#   successfulCalls  == 0, no calls completed before the timeout
#   failedCalls      == 0 because cancellation is tracked separately from completed provider failures
Write-Host "`n=== DEMO: Timeout (Scenario=SlowResponse, all calls time out) ===" -ForegroundColor Cyan
Write-Host "Sending 5 requests — expect all to return 504 due to timeout." -ForegroundColor DarkGray
1..5 | ForEach-Object {
  Invoke-Chat "Request $_ of 5"
}
Show-Stats

# RESET:
#   Stop and restart the API to reset the process-local provider counters.
#   Remove-Item Env:FakeChatClientOptions__Scenario -ErrorAction SilentlyContinue

# —— Demo 2: ServiceUnavailable ———————————————————————————————————————————————————
# Switch to ServiceUnavailable scenario: every request fails immediately with HTTP 503,
# simulating provider unavailability. Timeout is not reached.
#
# OBSERVE in this terminal: "503  title: The AI provider returned an error."
# OBSERVE in the app console: provider failure response with no [TIMEOUT] entry
# OBSERVE in /stats:          totalCalls == failedCalls, no successful calls
#
# Switch command: $env:FakeChatClientOptions__Scenario="ServiceUnavailable"; dotnet run
# Write-Host "`n=== DEMO: ServiceUnavailable (Scenario=ServiceUnavailable) ===" -ForegroundColor Green
# Invoke-Chat "Request 1 (expect immediate failure)"
# Invoke-Chat "Request 2 (expect immediate failure)"

