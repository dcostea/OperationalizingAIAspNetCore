# stress.ps1 — WebApiTimeoutRetry demo script
# Teaches: Timeout + Retry
#
# Default appsettings: Scenario=TransientServerError, MaxRetryAttempts=2, AttemptTimeout=2s
#
# Demo 1 (Retry): Each logical request triggers up to 2 retries -> /stats shows TotalCalls > logical requests.
# Demo 2 (Timeout): Override scenario to SlowResponse -> timeout fires on each attempt, retry repeats.
#
# To demo the happy path, restart the app with:
#   $env:FakeChatClient__Scenario="None"; dotnet run

$base = "https://localhost:49280"
$chatBody = '{"message":"Hello, what is the weather today?"}'

function Invoke-Chat {
  param([string]$Label)
  Write-Host "`n--- $Label ---"
  try {
	$r = Invoke-RestMethod -Uri "$base/chat" -Method Post `
		 -ContentType "application/json" -Body $chatBody -SkipCertificateCheck
	Write-Host "200 OK  answer: $($r.answer)"
  }
  catch {
	$code = $_.Exception.Response?.StatusCode.value__ ?? "ERR"
	$body = $_.ErrorDetails.Message | ConvertFrom-Json -ErrorAction SilentlyContinue
	Write-Host "$code  title: $($body.title)"
  }
}

function Show-Stats {
  Write-Host "`n--- /stats ---"
  Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck | Format-List
}

# ── Demo 1: Retry exhausted (502) ───────────────────────────────────────────
# Scenario=TransientServerError; each request retries up to MaxRetryAttempts times.
# /stats will show TotalCalls = (logicalRequests * (MaxRetryAttempts + 1)).
Write-Host "`n=== DEMO: Retry exhausted -> 502 (Scenario=TransientServerError) ===" -ForegroundColor Cyan
Invoke-Chat "Request 1 (retried 2 times -> 3 total calls -> 502)"
Invoke-Chat "Request 2 (retried 2 times -> 3 total calls -> 502)"
Invoke-Chat "Request 3 (retried 2 times -> 3 total calls -> 502)"
Show-Stats

# ── Demo 2: Timeout on every attempt -> retry -> final 504 ──────────────────
# Restart the app with Scenario=SlowResponse before running this block.
# Write-Host "`n=== DEMO: Timeout on every attempt -> retry -> 504 (Scenario=SlowResponse) ===" -ForegroundColor Yellow
# Invoke-Chat "Request 1 (timeout per attempt, retried, final 504)"
# Show-Stats

# ── Demo 3: Happy path ───────────────────────────────────────────────────────
# Restart the app with Scenario=None before running this block.
# Write-Host "`n=== DEMO: Happy path (Scenario=None) ===" -ForegroundColor Green
# Invoke-Chat "Request 1 (should succeed)"
# Show-Stats
