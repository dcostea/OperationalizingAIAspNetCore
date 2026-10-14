#Requires -Version 7.0

param([switch]$IncludeHttp)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\CapacityTesting\demo.ps1')
$maxConcurrency = 1
$latencyMs = 400

$assertions = 0
function Assert-Equal($Actual, $Expected, [string]$Label) {
  if ($Actual -cne $Expected) { throw "$Label - expected '$Expected', got '$Actual'." }
  $script:assertions++
}

function New-Result([int]$Status, [double]$Milliseconds, [string]$Body, [string]$Failure = '') {
  [pscustomobject]@{ Status = $Status; Milliseconds = $Milliseconds; Body = $Body; Failure = $Failure }
}

function New-Success([double]$Milliseconds = 400) {
  New-Result 200 $Milliseconds '{"answer":"Simulated answer","replica":"api-1"}'
}

function Measure-Fixture([object[]]$Items) {
  Get-LoadSummary -Name 'Fixture' -Run 1 -ApiReplicas 3 -Results $Items -Duration ([TimeSpan]::FromSeconds(2))
}

$items = @(10,20,30,40,50 | ForEach-Object { New-Success $_ })
$items += New-Result 429 0.1 '{"title":"API capacity reached"}'
$items += New-Result 500 0.1 '{"title":"API capacity reached"}'
$items += New-Result 429 0.1 '{"title":"different quota"}'
$items += New-Result 200 0.1 '<html>invalid</html>'
$items += New-Result 200 0.1 '{}'
$items += New-Result 200 0.1 '{"replica":"api-1"}'
$items += New-Result 0 30000 '' 'Transport error'
$result = Measure-Fixture $items
Assert-Equal $result.Requests 12 'Offered workload retained in the report'
Assert-Equal $result.BurstSize 3 'Configured burst size retained'
Assert-Equal $result.MaxP95Ms 600 'Declared latency target retained'
Assert-Equal $result.MaxRejectionPct 5 'Declared rejection target retained'
Assert-Equal $result.Successes 5 'Successful sample size'
Assert-Equal $result.P50Ms 30 'Nearest-rank p50'
Assert-Equal $result.P95Ms 50 'Nearest-rank p95 excludes failures'
Assert-Equal $result.Api429s 1 'HTTP status AND title must match'
Assert-Equal $result.TransportErrors 1 'Transport failure accounting'
Assert-Equal $result.Other 5 'Unexpected HTTP responses and malformed envelopes'
Assert-Equal $result.SuccessRps 2.5 'Whole-run successful throughput'
Assert-Equal $result.IdealRps 7.5 'Three-replica theoretical ceiling'
Assert-Equal $result.Replicas 'api-1:5' 'Serving replicas'
Assert-Equal ($result.Successes + $result.Api429s + $result.TransportErrors + $result.Other) $items.Count 'All requests accounted for'
Assert-Equal $result.Verdict 'FAIL' 'Failures must prevent a pass despite fast successful responses'
Assert-Equal $result.Reason 'API 429s exceed 5%; 1 transport error(s); 5 other failure(s)' 'Actionable failure reasons'

$atBoundary = @(1..19 | ForEach-Object { New-Success 600 })
$atBoundary += New-Result 429 0.1 '{"title":"API capacity reached"}'
$result = Measure-Fixture $atBoundary
Assert-Equal $result.RejectionPct 5 'Exact rejection boundary'
Assert-Equal $result.P95Ms 600 'Exact latency boundary'
Assert-Equal $result.Verdict 'PASS' 'Both thresholds are inclusive'
Assert-Equal $result.Reason 'All targets met' 'Passing reason'

$atBoundary[0] = New-Success 600.04
$result = Measure-Fixture $atBoundary
Assert-Equal $result.P95Ms 600 'Display rounds to threshold'
Assert-Equal $result.Verdict 'FAIL' 'Unrounded p95 must still fail'
Assert-Equal $result.Reason 'p95 exceeds 600 ms' 'Latency failure reason'

$rejectionOnly = @(1..18 | ForEach-Object { New-Success })
$rejectionOnly += New-Result 429 0.1 '{"title":"API capacity reached"}'
$result = Measure-Fixture $rejectionOnly
Assert-Equal $result.Verdict 'FAIL' 'Above rejection threshold'
Assert-Equal $result.Reason 'API 429s exceed 5%' 'Rejection failure reason'

$MaxRejectionPct = 4.78
$roundingBoundary = @(1..20 | ForEach-Object { New-Success })
$roundingBoundary += New-Result 429 0.1 '{"title":"API capacity reached"}'
$result = Measure-Fixture $roundingBoundary
Assert-Equal $result.RejectionPct 4.8 'Rounded rejection display'
Assert-Equal $result.Verdict 'PASS' 'Raw 4.7619 percent passes the 4.78 percent target'
$MaxRejectionPct = 5

$result = Measure-Fixture @((New-Result 0 50 '' 'Transport error'))
Assert-Equal $result.Successes 0 'Zero successes'
Assert-Equal $result.P50Ms $null 'No p50 without successes'
Assert-Equal $result.P95Ms $null 'No p95 without successes'
Assert-Equal $result.SuccessRps 0 'Zero productive throughput'
Assert-Equal $result.Verdict 'FAIL' 'No-success run cannot pass'
Assert-Equal $result.Reason 'No successful responses; 1 transport error(s)' 'No-success failure reasons'

$MaxRejectionPct = 100
$result = Measure-Fixture @((New-Result 429 1 '{"title":"API capacity reached"}'))
Assert-Equal $result.Verdict 'FAIL' 'Even a permissive rejection target requires successful responses'
$MaxRejectionPct = 5

foreach ($failure in @(
  (New-Result 0 1 '' 'Transport error'),
  (New-Result 500 1 '{}')
)) {
  $result = Measure-Fixture @((New-Success), $failure)
  Assert-Equal $result.Verdict 'FAIL' 'Transport or other failure independently prevents passing'
}

$result = Measure-Fixture @((New-Success 321))
Assert-Equal $result.P50Ms 321 'Single successful p50'
Assert-Equal $result.P95Ms 321 'Single successful p95'
Assert-Equal $result.Verdict 'PASS' 'Successful, fast, error-free run'

$pass = $result
$fail = Measure-Fixture @((New-Success 700))
$decision = Get-ScenarioVerdict -Measurements @($pass, $pass, $pass)
Assert-Equal $decision.TargetMet 'YES' 'All repeated runs pass'
Assert-Equal $decision.PassingRuns '3/3' 'All passing runs counted'
$decision = Get-ScenarioVerdict -Measurements @($pass, $fail, $pass)
Assert-Equal $decision.TargetMet 'NO' 'One failed repeat must not be hidden'
Assert-Equal $decision.PassingRuns '2/3' 'Only passing runs counted'

$report = Show-LoadReport -Measurements @($pass, $fail, $fail) 6>&1 | Out-String
Assert-Equal ($report.Contains('Fixture: target met = NO (1/3 runs passed) - p95 exceeds 600 ms')) $true 'Compact decision preserves failed repeats'
Assert-Equal ([regex]::Matches($report, 'p95 exceeds 600 ms').Count) 1 'Repeated failure reason is printed once'
Assert-Equal ($report.Contains('Served by: api-1')) $true 'Serving replica remains visible'
Assert-Equal ($report.Contains('OK/s') -and $report.Contains('P50Ms') -and $report.Contains('P95Ms')) $true 'Key measurements remain visible'
Assert-Equal ([regex]::Matches($report, '(?m)^\s*3\s+1\s+').Count) 3 'All three measurement rows remain visible'
Assert-Equal $pass.IdealRps 7.5 'Full measurement data remains intact for CSV'

$report = Show-LoadReport -Measurements @($pass, $pass, $pass) 6>&1 | Out-String
Assert-Equal ($report.Contains('target met = YES (3/3 runs passed) - All targets met')) $true 'Compact passing decision'

$noSuccess = Measure-Fixture @((New-Result 0 50 '' 'Transport error'))
$report = Show-LoadReport -Measurements @($noSuccess) 6>&1 | Out-String
Assert-Equal ($report.Contains('No successful responses; 1 transport error(s)')) $true 'Transport failures are not hidden by compact output'
Assert-Equal ($report.Contains('Served by: none')) $true 'No serving replicas is explicit'

Assert-Equal $Requests 60 'Default request count'
Assert-Equal $Concurrency 3 'Default burst size'
Assert-Equal $Runs 3 'Default repeated runs'
Assert-Equal $pass.PermitsPerReplica 1 'Per-replica concurrency remains in CSV data'
Assert-Equal $pass.SimulatedLatencyMs 400 'Simulated latency remains in CSV data'
Assert-Equal $processes.Count 0 'Synthetic checks do not start processes'

if (!$IncludeHttp) {
  Write-Host "$assertions capacity measurement, decision, and output assertions passed. No APIs were started."
  return
}

# Exercise the native HTTP driver against two local instances of the existing fake-backed API.
dotnet build $project --configuration Release --no-restore --nologo --verbosity quiet
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
$logDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ("capacity-http-tests-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $logDirectory | Out-Null
$probes = @(1..3 | ForEach-Object { [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0) })
try {
  foreach ($probe in $probes) { $probe.Start() }
  $ports = @($probes | ForEach-Object { $_.LocalEndpoint.Port })
}
finally {
  foreach ($probe in $probes) { $probe.Stop() }
}
$fastUrl = "http://127.0.0.1:$($ports[0])"
$slowUrl = "http://127.0.0.1:$($ports[1])"
$unusedUrl = "http://127.0.0.1:$($ports[2])"
$body = '{"message":"native PowerShell HTTP test"}'

try {
  $latencyMs = 40
  $fastProcess = Start-Application -Port $ports[0] -Replica 'test-fast'
  $latencyMs = 1600
  $slowProcess = Start-Application -Port $ports[1] -Replica 'test-slow'
  Wait-UntilReady -BaseUrl $fastUrl -Process $fastProcess
  Wait-UntilReady -BaseUrl $slowUrl -Process $slowProcess
  foreach ($url in $fastUrl, $slowUrl) {
    Invoke-WebRequest -Uri "$url/chat" -Method Post -Body $body -ContentType 'application/json' | Out-Null
  }

  $mixed = @(Invoke-RequestBurst -Urls @("$fastUrl/chat", "$slowUrl/chat", "$unusedUrl/chat") -Body $body)
  Assert-Equal $mixed.Count 3 'Parallel requests all produce a result'
  $fast = @($mixed | Where-Object { $_.Body -match 'test-fast' })
  $slow = @($mixed | Where-Object { $_.Body -match 'test-slow' })
  $transport = @($mixed | Where-Object Status -eq 0)
  Assert-Equal $fast.Count 1 'Fast response retained'
  Assert-Equal $slow.Count 1 'Slow response retained'
  Assert-Equal $transport.Count 1 'Connection failure does not discard successful requests'
  Assert-Equal $fast[0].Status 200 'Fast HTTP status preserved'
  Assert-Equal $slow[0].Status 200 'Slow HTTP status preserved'
  Assert-Equal (($fast[0].Body | ConvertFrom-Json).answer) 'native PowerShell HTTP test' 'POST body and response preserved'
  Assert-Equal ($slow[0].Milliseconds - $fast[0].Milliseconds -gt 1000) $true 'Each duration stops independently, not after the slowest request'
  Assert-Equal ([string]::IsNullOrWhiteSpace($transport[0].Failure)) $false 'Transport error retains diagnostic information'

  $overload = @(Invoke-RequestBurst -Urls @("$slowUrl/chat", "$slowUrl/chat") -Body $body)
  Assert-Equal (@($overload | Where-Object Status -eq 200).Count) 1 'One request admitted'
  $rejected = @($overload | Where-Object Status -eq 429)
  Assert-Equal $rejected.Count 1 'HTTP 429 is a response, not a transport error'
  Assert-Equal (($rejected[0].Body | ConvertFrom-Json).title) 'API capacity reached' 'Rejected response body retained'
  Assert-Equal $rejected[0].Failure '' 'HTTP failure has no transport failure'

  $notFound = @(Invoke-RequestBurst -Urls @("$fastUrl/missing") -Body $body)
  Assert-Equal $notFound[0].Status 404 'Unexpected HTTP status preserved'
  Assert-Equal $notFound[0].Failure '' 'Unexpected HTTP status is not a transport failure'
  $badRequest = @(Invoke-RequestBurst -Urls @("$fastUrl/chat") -Body '{')
  Assert-Equal $badRequest[0].Status 400 'Invalid request is counted as HTTP 400'

  $timeout = @(Invoke-RequestBurst -Urls @("$slowUrl/chat") -Body $body -TimeoutSeconds 1)
  Assert-Equal $timeout[0].Status 0 'Timed-out request is counted as a transport error'
  Assert-Equal ([string]::IsNullOrWhiteSpace($timeout[0].Failure)) $false 'Timeout diagnostic retained'

  $Requests = 5
  $Concurrency = 3
  $partial = Invoke-Load -Name 'Partial final burst' -BaseUrls @($fastUrl) -Run 1
  Assert-Equal $partial.Requests 5 'Partial final burst sends exactly five requests, not six'
  Assert-Equal ($partial.Successes + $partial.Api429s + $partial.TransportErrors + $partial.Other) 5 'Every native HTTP result is accounted for'
  Assert-Equal $partial.TransportErrors 0 'No transport failure on the local partial-burst test'
  Assert-Equal $partial.Other 0 'No unexpected HTTP failure on the partial-burst test'
}
finally {
  foreach ($process in $processes) {
    if (!$process.HasExited) { Stop-Process -Id $process.Id }
    $process.WaitForExit()
    $process.Dispose()
  }
}
Write-Host "$assertions capacity assertions passed, including native parallel HTTP tests. Test API processes stopped. Logs: $logDirectory"
