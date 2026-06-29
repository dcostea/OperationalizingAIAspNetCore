<#
.SYNOPSIS
  Smoke-tests all three resilience patterns: retry, circuit breaker, and timeout.

.DESCRIPTION
  Assumes the WebApiCircuitBreaker API is already running (dotnet run).
  Run with appsettings.json Scenario = TransientServerError (the default) to
  exercise retry and circuit breaker. Switch Scenario to SlowResponse (with a
  tight AttemptTimeout) and restart to exercise timeout.

  Pattern 1 - Retry
	1 request -> 2 provider calls (original + 1 retry) -> 502 Bad Gateway.

  Pattern 2 - Circuit Breaker
	Burst of requests. Breaker opens after MinimumThroughput failures at >=
	FailureRatio. Remaining requests fail fast with 503 Service Unavailable.

  Pattern 3 - Timeout (restart API with Scenario=SlowResponse first)
	1 request with AttemptTimeout < LatencyMs -> 504 Gateway Timeout.

.PARAMETER BaseUrl
  Base address of the running API.

.PARAMETER Count
  Number of burst requests for the circuit-breaker pattern.

.PARAMETER Concurrency
  Parallel requests per wave for the burst.

.EXAMPLE
  # Default: retry + circuit breaker (Scenario = TransientServerError in appsettings).
  ./stress.ps1

.EXAMPLE
  # Timeout demo: restart API with Scenario=SlowResponse, AttemptTimeout=200ms first.
  ./stress.ps1 -Pattern Timeout
#>

[CmdletBinding()]
param(
  [string]$BaseUrl    = "http://localhost:49277",
  [int]$Count         = 15,
  [int]$Concurrency   = 5,
  [ValidateSet("All","Retry","CircuitBreaker","Timeout")]
  [string]$Pattern    = "All"
)

$ErrorActionPreference = "Continue"
$ProgressPreference    = "SilentlyContinue"

function Send-Request([string]$Message = "hello")
{
  $body = @{ message = $Message } | ConvertTo-Json
  try
  {
	$text = Invoke-RestMethod -Uri "$BaseUrl/chat" -Method Post -Body $body -ContentType "application/json"
	Write-Host "  200 OK  : $text" -ForegroundColor Green
	return 200
  }
  catch
  {
	$status = [int]$_.Exception.Response.StatusCode
	try   { $title = ($_.ErrorDetails.Message | ConvertFrom-Json).title }
	catch { $title = $_.Exception.Message }
	Write-Host ("  HTTP {0,-3}: {1}" -f $status, $title) -ForegroundColor Yellow
	return $status
  }
}

function Show-Stats
{
  try   { Invoke-RestMethod -Uri "$BaseUrl/stats" | Select-Object totalCalls, successfulCalls, transientServerErrorCalls | Format-List }
  catch { Write-Host "  /stats unavailable: $($_.Exception.Message)" -ForegroundColor DarkGray }
}

# ── Pattern 1: Retry ──────────────────────────────────────────────────────────
if ($Pattern -in "All","Retry")
{
  Write-Host ""
  Write-Host "══════════════════════════════════════════════════" -ForegroundColor Magenta
  Write-Host "  PATTERN 1 — RETRY" -ForegroundColor Magenta
  Write-Host "  Scenario : TransientServerError (500 every call)" -ForegroundColor Magenta
  Write-Host "  Expected : 1 request -> 2 provider calls -> 502" -ForegroundColor Magenta
  Write-Host "══════════════════════════════════════════════════" -ForegroundColor Magenta
  Send-Request "does retry work?"
  Write-Host ""
  Write-Host "  Provider stats (totalCalls should be 2 for 1 logical request):" -ForegroundColor Cyan
  Show-Stats
}

# ── Pattern 2: Circuit Breaker ────────────────────────────────────────────────
if ($Pattern -in "All","CircuitBreaker")
{
  Write-Host ""
  Write-Host "══════════════════════════════════════════════════" -ForegroundColor Magenta
  Write-Host "  PATTERN 2 — CIRCUIT BREAKER" -ForegroundColor Magenta
  Write-Host "  Scenario : TransientServerError (500 every call)" -ForegroundColor Magenta
  Write-Host "  Expected : first few -> 502, then breaker -> 503 fail-fast" -ForegroundColor Magenta
  Write-Host "══════════════════════════════════════════════════" -ForegroundColor Magenta

  Write-Host "  Firing $Count requests ($Concurrency at a time)..." -ForegroundColor Cyan
  $statuses = 1..$Count | ForEach-Object -ThrottleLimit $Concurrency -Parallel {
	$body = @{ message = "burst $_" } | ConvertTo-Json
	try
	{
	  Invoke-RestMethod -Uri "$using:BaseUrl/chat" -Method Post -Body $body -ContentType "application/json" | Out-Null
	  200
	}
	catch { [int]$_.Exception.Response.StatusCode }
  }

  Write-Host ""
  Write-Host "  Status summary:" -ForegroundColor Cyan
  $statuses | Group-Object | Sort-Object Name | ForEach-Object {
	$label = switch ([int]$_.Name)
	{
	  200 { "200 OK  (success)" }
	  502 { "502 Bad Gateway  (retries exhausted, circuit closed)" }
	  503 { "503 Unavailable  (circuit OPEN, failing fast)" }
	  default { "$($_.Name)" }
	}
	Write-Host ("    {0,-4} x {1}" -f $_.Count, $label)
  }

  Write-Host ""
  Write-Host "  Provider stats (totalCalls << $Count once breaker shields the provider):" -ForegroundColor Cyan
  Show-Stats

  Write-Host ""
  Write-Host "  Waiting for break duration (15 s) to expire..." -ForegroundColor DarkGray
  Start-Sleep -Seconds 17
  Write-Host "  Recovery request (circuit should be half-open, provider must now succeed):" -ForegroundColor Cyan
  Write-Host "  NOTE: switch Scenario to None in appsettings and restart to see 200 OK here." -ForegroundColor DarkGray
  Send-Request "are you back?"
}

# ── Pattern 3: Timeout ────────────────────────────────────────────────────────
if ($Pattern -in "All","Timeout")
{
  Write-Host ""
  Write-Host "══════════════════════════════════════════════════" -ForegroundColor Magenta
  Write-Host "  PATTERN 3 — TIMEOUT" -ForegroundColor Magenta
  Write-Host "  Requires : Scenario=SlowResponse, AttemptTimeout < LatencyMs" -ForegroundColor Magenta
  Write-Host "  Expected : 504 Gateway Timeout" -ForegroundColor Magenta
  Write-Host "══════════════════════════════════════════════════" -ForegroundColor Magenta
  Send-Request "will this time out?"
}

Write-Host ""
Write-Host "Smoke test complete." -ForegroundColor Green


