# stress.ps1 — TokenBudgetAwareControl demo script
# Teaches: proactive client-side TOKEN-based admission control inside the IChatClient pipeline
#
# Default appsettings:
#   ClientTokenBudget: TokensPerWindow=200 tokens per 20-second window,
#                      ReservedOutputTokens=32, QueueLimit=0 (fail fast)
#   FakeChatClient:    Scenario=TokenRateLimited, TokenLimit=200 tokens per 20-second window
#                      (aligned with ClientTokenBudget to demonstrate client-side protection)
#
# Token cost estimate (how the middleware calculates it):
#   estimated cost = (prompt characters / 4) + ReservedOutputTokens
#
# For the cleanest numbers, restart the app before each demo so the 20-second window starts fresh.
#
# HOW TO RUN:
#   1. Start the API:  cd TokenBudgetAwareControl; dotnet run
#   2. In a new terminal: cd TokenBudgetAwareControl; ./stress.ps1

$base = "https://localhost:49482"

# —— Preflight: verify the API is reachable ——————————————————————————————————
try {
  Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck -ErrorAction Stop | Out-Null
} catch {
  Write-Host "API not reachable at $base. Start the app first: cd TokenBudgetAwareControl; dotnet run" -ForegroundColor Red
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
$retryAfterText = $retryAfter ? "retry after ~${retryAfter}s" : "no retry-after (request could never fit the budget)"
Write-Host "[$code]  title: $($errBody.title)  ($retryAfterText)" -ForegroundColor Yellow
  }
}

function Show-Stats {
  Write-Host "`n--- /stats ---"
  Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck | Format-List
}

# —— Demo 1: many small prompts exhaust the token budget by COUNT ————————————
# Short prompt: "Explain throughput limits in one paragraph" = ~42 chars -> 10 prompt tokens
# estimated cost = 10 + 32 (reserved output) = 42 tokens per call
# 200-token budget / 42 cost per call -> ~4 calls fit before the budget is exhausted
#
# OBSERVE in this terminal:
#   Requests 1-4:  "[200 OK]  answer: ..."     <- within budget, provider called
#   Requests 5-8:  "429  title: The request was rejected by the client-side token budget..."
#                  "(retry after ~Xs)"        <- X seconds until the 20-second window resets
#
# OBSERVE in the app console (Serilog):
#   [HTTP REQUEST N] Completed — ...           <- accepted calls
#   [HTTP REQUEST N] Rejected locally by the token budget - the local token budget is exhausted...
#                                                        <- rejected calls, provider NOT called
#
# OBSERVE in /stats after the burst — the key point:
#   totalProviderCalls            ~= 4  (provider was called at most 4 times)
#   successfulProviderCalls       ~= 4
#   tokenRateLimitedCalls == 0  <- the provider's own token quota was NEVER reached
#                                   because the client middleware blocked the over-budget calls
$shortPrompt = "Explain throughput limits in one paragraph"
Write-Host "`n=== DEMO 1: burst of 8 short prompts (client budget fits ~4 per 20-second window) ===" -ForegroundColor Cyan
Write-Host "Each call costs ~42 estimated tokens (10 prompt + 32 reserved output); 200-token budget -> ~4 fit." -ForegroundColor DarkGray
1..8 | ForEach-Object {
  Invoke-Chat "Request $_ of 8" $shortPrompt
}
Show-Stats

# —— Demo 2: one oversized prompt exhausts the token budget by SIZE ——————————
# A single prompt whose estimated cost alone EXCEEDS the entire 200-token budget.
# The middleware rejects it immediately — it could never fit even a freshly reset window.
# The provider is NEVER called. No retryAfterSeconds is included in the response
# because waiting for the window to reset would not help: the request is simply too large.
#
# Prompt: ("This is a very long prompt..." repeated 10x) ~= 720 chars -> 180 prompt tokens
# estimated cost = 180 + 32 = 212 tokens > 200-token budget -> instant rejection
#
# OBSERVE in this terminal:
#   "429  title: The request was rejected by the client-side token budget..."
#   "(no retry-after (request could never fit the budget))"   <- no retry hint
#
# OBSERVE in the app console:
#   [TOKEN BUDGET] Request needs an estimated 212 tokens, which exceeds the entire
#                  200-token budget. Rejected locally — provider not called.
#
# OBSERVE in /stats:
#   totalProviderCalls unchanged from Demo 1  (the oversized request never reached the provider)
#
# Restart the app (or wait 20 s) before running so Demo 1 does not skew the window.
$longPrompt = "This is a very long prompt used to demonstrate token-budget admission control. " * 10
Write-Host "`n=== DEMO 2: one oversized prompt (estimated cost alone exceeds the whole budget) ===" -ForegroundColor Yellow
Write-Host "Prompt cost ~212 tokens > 200-token budget -> instant rejection, provider never called." -ForegroundColor DarkGray
Invoke-Chat "Oversized request" $longPrompt
Show-Stats

# —— Demo 3: the window resets ————————————————————————————————————————————————
# Wait for the 20-second window to expire, then a short request succeeds again.
#
# OBSERVE in this terminal: "[200 OK]  answer: ..." after the sleep
# OBSERVE in /stats: estimatedProviderTokensInCurrentWindow resets, successfulProviderCalls increments again
#
# Write-Host "`n=== DEMO 3: after the window resets ===" -ForegroundColor Green
# Start-Sleep -Seconds 20
# Invoke-Chat "Request after window reset (should succeed)" $shortPrompt
# Show-Stats