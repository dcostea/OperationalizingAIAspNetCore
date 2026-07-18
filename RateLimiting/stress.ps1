# stress.ps1 — RateLimiting demo script
# Teaches: proactive client-side rate limiting inside the IChatClient pipeline
#
# Default appsettings deliberately misalign the limits for this teaching demo:
#   RateLimiterOptions: PermitLimit=8 requests per 10-second window, QueueLimit=0 (fail fast)
#   FakeChatClientOptions: Scenario=RequestRateLimited, RequestLimitPerMinute=30 evaluated in
#                          10-second windows -> the provider accepts only 5 per window
#
# This makes both independent 429 paths visible in one 10-request burst:
#   Requests 1-5  -> [200 OK]       (accepted locally and by the provider)
#   Requests 6-8  -> provider 429   (accepted locally, rejected by the provider)
#   Requests 9-10 -> local 429      (rejected locally, provider never called)
# In production, configure the local limit at or below the provider quota.
#
# For the cleanest numbers, restart the app before each burst so the window starts fresh.
#
# HOW TO RUN:
#   1. Start the API:  cd RateLimiting; dotnet run
#   2. In a new terminal: cd RateLimiting; ./stress.ps1

$base = "https://localhost:49480"
$chatBody = '{"message":"Hello, what is the weather today?"}'

# —— Preflight: verify the API is reachable ——————————————————————————————————
try {
  Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck -ErrorAction Stop | Out-Null
} catch {
  Write-Host "API not reachable at $base. Start the app first: cd RateLimiting; dotnet run" -ForegroundColor Red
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

# —— Demo: both independent rate limiters ————————————————————————————————————
# A burst of 10 sequential requests inside one 10-second window.
#
# OBSERVE in this terminal:
#   Requests 1-5: "[200 OK]  answer: ..."
#   Requests 6-8: "429  title: The AI provider rejected the request..."
#   Requests 9-10: "429  title: The request was rejected by the client-side rate limiter..."
#
# OBSERVE in the app console (Serilog):
#   Requests 6-8 are rejected by the provider after reaching FakeChatClient.
#   Requests 9-10 are rejected locally before FakeChatClient is called.
#
# OBSERVE in /stats after the burst:
#   TotalCalls      == 8  (requests 9-10 never reached the provider)
#   SuccessfulCalls == 5
#   FailedCalls     == 3  (provider-side 429 responses)
Write-Host "`n=== DEMO: burst of 10 with provider limit 5 and local limit 8 ===" -ForegroundColor Cyan
Write-Host "Requests 1-5 -> 200; requests 6-8 -> provider 429; requests 9-10 -> local 429" -ForegroundColor DarkGray
1..10 | ForEach-Object {
  Invoke-Chat "Request $_ of 10"
}
Show-Stats

# —— Optional: demonstrate that the window resets ————————————————————————————
# Wait for the 10-second window to expire, then a single request succeeds again.
# This proves the rate limiter is a sliding window, not a permanent block.
#
# OBSERVE in this terminal: "[200 OK]  answer: ..." after the sleep
# OBSERVE in /stats: providerCallsInCurrentRequestWindow reset to 1 (new window started)
#
# Write-Host "`n=== DEMO 3: after the window resets ===" -ForegroundColor Green
# Start-Sleep -Seconds 10
# Invoke-Chat "Request after window reset (should succeed)"
# Show-Stats
