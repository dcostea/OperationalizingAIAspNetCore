# stress.ps1 — RateLimiting demo script
# Teaches: proactive client-side rate limiting inside the IChatClient pipeline
#
# Default appsettings:
#   ClientRateLimiter: PermitLimit=5 requests per 10-second window, QueueLimit=0 (fail fast)
#   FakeChatClient:    Scenario=RequestRateLimited, RequestLimitPerMinute=30 evaluated in
#                      10-second windows -> the provider itself also accepts only 5 per window
#
# Because the two quotas are intentionally aligned, the UseRateLimiter middleware throttles
# the client BEFORE the provider's own limit is ever reached:
#   Requests 1-5  -> [200 OK]  (accepted locally, provider called and succeeds)
#   Requests 6-8  -> 429     (rejected by the CLIENT middleware, provider never called)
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

# —— Demo 1: client-side throttling protects the provider ————————————————————
# A burst of 8 sequential requests inside one 10-second window.
# The first 5 pass the client-side limiter and succeed; requests 6-8 are rejected
# locally WITHOUT ever reaching the provider.
#
# OBSERVE in this terminal:
#   Requests 1-5: "[200 OK]  answer: ..."
#   Requests 6-8: "429  title: The request was rejected by the client-side rate limiter..."
#
# OBSERVE in the app console (Serilog):
#   [HTTP REQUEST N] Completed — ...  <- for each of the 5 accepted calls
#   [HTTP REQUEST N] Rejected locally - the local budget is exhausted...
#                                                <- for each of the 3 rejected calls
#
# OBSERVE in /stats after the burst — this is the key point:
#   totalProviderCalls              == 5  (provider was called exactly 5 times, never more)
#   successfulProviderCalls         == 5
#   requestRateLimitedCalls == 0  <- the provider's own quota was NEVER reached
#                                    because the client middleware blocked requests 6-8
Write-Host "`n=== DEMO 1: burst of 8 (client permits 5, aligned with the provider's own quota) ===" -ForegroundColor Cyan
Write-Host "Requests 1-5 -> [200 OK]; requests 6-8 -> 429 from the CLIENT (provider not called)" -ForegroundColor DarkGray
1..8 | ForEach-Object {
  Invoke-Chat "Request $_ of 8"
}
Show-Stats

# —— Demo 2: misaligned quotas expose the provider's own 429 ————————————————
# Restart the app with a HIGHER client permit limit so it no longer shields the provider.
# Now some requests pass the client limiter but still get rejected by the PROVIDER (429).
#
# OBSERVE in this terminal:
#   Requests 1-8:  "[200 OK]" for most, then "429  title: The AI provider rejected the request..."
#   (The first 5 are accepted by both; requests 6-8 pass the client but hit the provider limit)
#
# OBSERVE in the app console:
#   [HTTP REQUEST N] [429 Too Many Requests] Rejected by provider — provider quota exhausted.
#
# OBSERVE in /stats:
#   totalProviderCalls              == 8  (all 8 reached the provider)
#   requestRateLimitedCalls  > 0  (provider returned 429 on the over-quota calls)
#
# Restart command: $env:ClientRateLimiter__PermitLimit="8"; dotnet run
# Write-Host "`n=== DEMO 2: misaligned quotas (client allows 8, provider only accepts 5) ===" -ForegroundColor Yellow
# 1..8 | ForEach-Object { Invoke-Chat "Request $_ of 8" }
# Show-Stats

# —— Demo 3: the window resets ————————————————————————————————————————————————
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