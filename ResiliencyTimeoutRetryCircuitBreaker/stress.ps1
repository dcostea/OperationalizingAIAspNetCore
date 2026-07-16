<#
.SYNOPSIS
  Smoke-tests all three resilience strategies: retry, circuit breaker, and timeout.

.DESCRIPTION
  Assumes the ResiliencyTimeoutRetryCircuitBreaker API is already running.
  Default appsettings: Scenario=CyclicServerError, MaxRetryAttempts=2,
  AttemptTimeout=2s, FailureRatio=0.5, SamplingDuration=10s, MinimumThroughput=3,
  BreakDuration=5s.

  SCENARIO MATRIX (configurable via appsettings.{scenario}.json or environment variables):

  1. CyclicServerError (appsettings.json — default)
	 Fails on every call where requestNumber % 4 != 0 (calls 1,2,3 fail; 4 succeeds; ...).
	 - Run:      dotnet run
	 - Behavior: ~75% failure rate triggers breaker to open after 3+ samples
	 - Lesson:   Circuit breaker fails fast when provider stays unhealthy

  2. RequestTimeout (appsettings.RequestTimeout.json)
	 FakeChatClient responds with HTTP 408 on every call.
	 - Run:      $env:FakeChatClient__Scenario="RequestTimeout"; dotnet run
	 - Behavior: 100% failure rate (408 is transient) → rapid circuit open → 503
	 - Lesson:   Timeout is transient; circuit breaker counts it as a failure

  3. NoResponse (appsettings.NoResponse.json)
	 FakeChatClient returns status 0 on every call (network failure).
	 - Run:      $env:FakeChatClient__Scenario="NoResponse"; dotnet run
	 - Behavior: 100% failure rate (status 0 is transient) → rapid circuit open → 503
	 - Lesson:   Network failures are transient; circuit breaker counts them as failures

  Pipeline (outermost → innermost): CircuitBreaker → Retry → Timeout → FakeChatClient
  Hybrid approach: MEAI chat-client middleware composition, Polly strategies inside.

  The breaker is RATIO-based (Polly-native): it opens when >= 50% of the calls in the
  last 10 s failed, once at least 3 calls were observed in that window.

  Pattern 1 - Retry
	1 logical request → up to 3 provider calls (original + MaxRetryAttempts=2).
	If a retry lands on call 4 (or 8, 12, ...) the circuit-breaker layer sees a success
	and the logical request gets 200 OK. Otherwise all 3 attempts fail → 502 Bad Gateway.

  Pattern 2 - Circuit Breaker
	Burst of requests. With a 75% per-call failure rate the ratio threshold is crossed
	quickly (>= 3 calls sampled, >= 50% failed) → breaker opens → subsequent requests
	get 503 Service Unavailable without touching the provider.
	After BreakDuration (5 s) the circuit goes HALF-OPEN and allows one probe.
	If the probe hits a success slot the circuit closes again.

  HOW TO RUN:
	1. Start the API (pick one scenario below):
	   - Default (CyclicServerError):   cd ResiliencyTimeoutRetryCircuitBreaker; dotnet run
	   - RequestTimeout variant:              $env:FakeChatClient__Scenario="RequestTimeout"; cd ResiliencyTimeoutRetryCircuitBreaker; dotnet run
	   - NoResponse variant:                  $env:FakeChatClient__Scenario="NoResponse"; cd ResiliencyTimeoutRetryCircuitBreaker; dotnet run
	2. In a new terminal: cd ResiliencyTimeoutRetryCircuitBreaker; ./stress.ps1

.PARAMETER BaseUrl
  Base address of the running API.

.PARAMETER Count
  Number of burst requests for the circuit-breaker pattern.

.PARAMETER Concurrency
  Parallel requests per wave for the burst.

.EXAMPLE
  # Default: retry + circuit breaker (Scenario=CyclicServerError in appsettings).
  ./stress.ps1

.EXAMPLE
  # Timeout demo: restart API with Scenario=SlowResponse first.
  ./stress.ps1 -Pattern Timeout

.NOTES
  HOW TO RUN:
	1. Start the API:  cd ResiliencyTimeoutRetryCircuitBreaker; dotnet run
	2. In a new terminal: cd ResiliencyTimeoutRetryCircuitBreaker; ./stress.ps1
#>

[CmdletBinding()]
param(
  [string]$BaseUrl    = "https://localhost:49276",
  [int]$Count         = 15,
  [int]$Concurrency   = 5,
  [ValidateSet("All","Retry","CircuitBreaker","Timeout")]
  [string]$Pattern    = "All"
)

$ErrorActionPreference = "Continue"
$ProgressPreference    = "SilentlyContinue"

# —— Preflight: verify the API is reachable ————————————————————————————————————
try {
  Invoke-RestMethod -Uri "$BaseUrl/stats" -ErrorAction Stop | Out-Null
} catch {
  Write-Host "API not reachable at $BaseUrl. Start the app first: cd ResiliencyTimeoutRetryCircuitBreaker; dotnet run" -ForegroundColor Red
  exit 1
}

function Send-Request([string]$Message = "hello")
{
  $body = @{ message = $Message } | ConvertTo-Json
  try
  {
$r = Invoke-RestMethod -Uri "$BaseUrl/chat" -Method Post -Body $body -ContentType "application/json"
Write-Host "  200 OK  : $($r.answer)" -ForegroundColor Green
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

# —— Pattern 1: Retry ——————————————————————————————————————————————————————————
if ($Pattern -in "All","Retry")
{
  Write-Host ""
  Write-Host "══════════════════════════════════════════════════════" -ForegroundColor Magenta
  Write-Host "  PATTERN 1 — RETRY" -ForegroundColor Magenta
  Write-Host "  Scenario : CyclicServerError (fails on calls 1,2,3; succeeds on call 4; ...)" -ForegroundColor Magenta
  Write-Host "  Expected : 1 logical request -> up to 3 provider calls -> 200 OK or 502" -ForegroundColor Magenta
  Write-Host "══════════════════════════════════════════════════════" -ForegroundColor Magenta
  Send-Request "does retry work?"

  Write-Host ""
  Write-Host "  OBSERVE in the app console:" -ForegroundColor Cyan
  Write-Host "    [RETRY] Attempt #N scheduled...  <- Polly retry is firing" -ForegroundColor Cyan
  Write-Host "    [OK] or [RETRIES EXHAUSTED]       <- outcome after all attempts" -ForegroundColor Cyan
  Write-Host "  OBSERVE in /stats (totalCalls should be up to 3 for 1 logical request):" -ForegroundColor Cyan
  Show-Stats
}

# —— Pattern 2: Circuit Breaker ————————————————————————————————————————————————
if ($Pattern -in "All","CircuitBreaker")
{
  Write-Host ""
  Write-Host "══════════════════════════════════════════════════════" -ForegroundColor Magenta
  Write-Host "  PATTERN 2 — CIRCUIT BREAKER (ratio-based)" -ForegroundColor Magenta
  Write-Host "  Scenario : CyclicServerError (FailureRatio=0.5, MinimumThroughput=3, SamplingDuration=10s)" -ForegroundColor Magenta
  Write-Host "  Expected : once >=3 calls sampled and >=50% failed, the circuit opens -> 503 fail-fast" -ForegroundColor Magenta
  Write-Host "══════════════════════════════════════════════════════" -ForegroundColor Magenta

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
  200 { "200 OK  (success — retry landed on a good slot)" }
  502 { "502 Bad Gateway  (retries exhausted, circuit was closed)" }
  503 { "503 Unavailable  (circuit OPEN — provider was NOT called)" }
  default { "$($_.Name)" }
}
Write-Host ("    {0,-4} x {1}" -f $_.Count, $label)
  }

  Write-Host ""
  Write-Host "  OBSERVE in the app console:" -ForegroundColor Cyan
  Write-Host "    [CIRCUIT STATE: OPEN] Circuit opened for 5s...  <- breaker tripped (ratio threshold crossed)" -ForegroundColor Cyan
  Write-Host "    [CIRCUIT OPEN] Chat request short-circuited...  <- fail-fast, no provider call" -ForegroundColor Cyan
  Write-Host "  OBSERVE in /stats (totalCalls << $Count once breaker shields the provider):" -ForegroundColor Cyan
  Show-Stats

  Write-Host ""
  Write-Host "  Waiting for break duration (5 s) to expire..." -ForegroundColor DarkGray
  Start-Sleep -Seconds 6
  Write-Host "  Recovery probe (circuit is half-open; one probe request is allowed):" -ForegroundColor Cyan
  Write-Host "  CyclicServerError succeeds every 4th provider call, so the probe may or may not close the circuit." -ForegroundColor DarkGray

  Send-Request "are you back?"

  Write-Host ""
  Write-Host "  OBSERVE in the app console after the probe:" -ForegroundColor Cyan
  Write-Host "    [CIRCUIT STATE: HALF-OPEN] Sending one probe request...  <- breaker testing health" -ForegroundColor Cyan
  Write-Host "    [CIRCUIT STATE: CLOSED] Circuit closed...                <- probe succeeded, circuit healthy again" -ForegroundColor Cyan
  Write-Host "    [CIRCUIT STATE: OPEN]   Circuit opened...                <- probe failed, breaker re-opens" -ForegroundColor Cyan
}

# —— Pattern 3: Timeout ————————————————————————————————————————————————————————
if ($Pattern -in "All","Timeout")
{
  Write-Host ""
  Write-Host "══════════════════════════════════════════════════════" -ForegroundColor Magenta
  Write-Host "  PATTERN 3 — TIMEOUT" -ForegroundColor Magenta
  Write-Host "  Requires : Scenario=SlowResponse, AttemptTimeout < SlowLatencyMs" -ForegroundColor Magenta
  Write-Host "  Expected : 504 Gateway Timeout (timeout fires on every attempt; retry exhausted)" -ForegroundColor Magenta
  Write-Host "  Restart  : `$env:FakeChatClient__Scenario='SlowResponse'; dotnet run" -ForegroundColor Magenta
  Write-Host "══════════════════════════════════════════════════════" -ForegroundColor Magenta

  Send-Request "will this time out?"

  Write-Host ""
  Write-Host "  OBSERVE in the app console:" -ForegroundColor Cyan
  Write-Host "    [TIMEOUT] Timeout fired after 00:00:02.  <- fires on every attempt" -ForegroundColor Cyan
  Write-Host "    [RETRY]   Attempt #N scheduled. ...      <- timeout is retried like a server error" -ForegroundColor Cyan
  Write-Host "    [TIMEOUT] Chat request timed out after exhausting all retry attempts" -ForegroundColor Cyan
  Write-Host "  OBSERVE in /stats: totalCalls == 3 per logical request (3 timeouts, 0 successes)" -ForegroundColor Cyan
  Show-Stats
}

Write-Host ""
