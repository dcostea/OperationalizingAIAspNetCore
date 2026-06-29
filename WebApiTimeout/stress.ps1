# stress.ps1 — WebApiTimeout demo script
# Teaches: Timeout + Fallback
#
# Default appsettings: Scenario=SlowResponse, LatencyMs=3000ms, AttemptTimeout=2s
# The provider takes 3 seconds; the 2-second timeout fires first -> 504 + fallback answer.
#
# To demo the happy path, restart the app with:
#   $env:FakeChatClient__Scenario="None"; dotnet run

$base = "https://localhost:49278"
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
	Write-Host "     fallback: $($body.extensions.fallbackAnswer)"
  }
}

function Show-Stats {
  Write-Host "`n--- /stats ---"
  Invoke-RestMethod -Uri "$base/stats" -SkipCertificateCheck | Format-List
}

# ── Demo 1: Timeout with fallback ───────────────────────────────────────────
# Default scenario is SlowResponse; the 2-second timeout fires -> 504 + fallback.
Write-Host "`n=== DEMO: Timeout -> Fallback (Scenario=SlowResponse) ===" -ForegroundColor Cyan
Invoke-Chat "Request 1 (should timeout and return fallback)"
Invoke-Chat "Request 2 (same — timeout is stateless)"
Show-Stats

# ── Demo 2: Happy path ───────────────────────────────────────────────────────
# Restart the app with Scenario=None before running this block.
# Write-Host "`n=== DEMO: Happy path (Scenario=None) ===" -ForegroundColor Green
# Invoke-Chat "Request 1 (should succeed)"
# Show-Stats
