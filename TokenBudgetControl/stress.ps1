# stress.ps1 — TokenBudgetControl demo script
# Teaches: proactive client-side TOKEN-based admission control inside the IChatClient pipeline
#
# Default appsettings deliberately misalign the limits for this teaching demo:
#   TokenBudgetOptions: TokensPerWindow=80, ReservedOutputTokens=5, QueueLimit=0
#   FakeChatClientOptions: Scenario=TokenRateLimited, TokenLimit=50
#   Both use a 20-second window.
#
# The 20-character prompt makes both estimates 10 tokens per provider call:
#   Local:    20 / 4 input + 5 reserved output = 10
#   Provider: 20 / 4 input + 20 / 4 echoed output = 10
#
# Requests 1-5  -> 200 OK       (50 provider tokens consumed)
# Requests 6-8  -> provider 429 (pass the 80-token local budget)
# Requests 9-10 -> local 429    (provider is not called)
# In production, configure the local budget at or below the provider quota.
#
# For the cleanest numbers, restart the app before the burst so the 20-second window starts fresh.
#
# HOW TO RUN:
#   1. Start the API:  cd TokenBudgetControl; dotnet run
#   2. In a new terminal: cd TokenBudgetControl; ./stress.ps1

$base = "https://localhost:49482"

# —— Preflight: verify the API is reachable ——————————————————————————————————
try {
  Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck -ErrorAction Stop | Out-Null
} catch {
  Write-Host "API not reachable at $base. Start the app first: cd TokenBudgetControl; dotnet run" -ForegroundColor Red
  exit 1
}

function Invoke-Chat {
  param([string]$Label, [string]$Message)
  Write-Host "`n--- $Label ---"
  $body = @{ message = $Message } | ConvertTo-Json
  try {
$r = Invoke-RestMethod -Uri "$base/chat" -Method Post `
 -ContentType "application/json" -Body $body -SkipCertificateCheck
Write-Host "[200 OK]  answer: $($r.answer)" -ForegroundColor Green
  }
  catch {
$code = $_.Exception.Response?.StatusCode.value__ ?? "ERR"
$errBody = $_.ErrorDetails.Message | ConvertFrom-Json -ErrorAction SilentlyContinue
$retryAfter = $errBody.retryAfterSeconds
$retryAfterText = $retryAfter ? "  (retry after ~${retryAfter}s)" : ""
Write-Host "[$code]  title: $($errBody.title)$retryAfterText" -ForegroundColor Yellow
  }
}

function Show-Stats {
  Write-Host "`n--- /stats ---"
  Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck | Format-List
}

# —— Demo: both independent token budgets ————————————————————————————————————
# The local limiter charges permits before calling the provider. Provider failures still consume
# local permits because the outbound call was admitted and attempted.
#
# OBSERVE in this terminal:
#   Requests 1-5:  "[200 OK]"
#   Requests 6-8:  "429  title: The AI provider rejected the request..."
#   Requests 9-10: "429  title: The request was rejected by the client-side token budget..."
#
# OBSERVE in the app console (Serilog):
#   Requests 6-8 are rejected by FakeChatClient's provider token quota.
#   Requests 9-10 are rejected locally before FakeChatClient is called.
#
# OBSERVE in /stats after the burst:
#   TotalCalls      == 8  (requests 9-10 never reached the provider)
#   SuccessfulCalls == 5
#   FailedCalls     == 3  (provider-side token 429 responses)
$fixedPrompt = "Explain rate limits."
Write-Host "`n=== DEMO: 10 requests with provider budget 50 and local budget 80 ===" -ForegroundColor Cyan
Write-Host "Each request costs 10 estimated tokens; 1-5 succeed, 6-8 hit provider 429, 9-10 hit local 429." -ForegroundColor DarkGray
1..10 | ForEach-Object {
  Invoke-Chat "Request $_ of 10" $fixedPrompt
}
Show-Stats

