#Requires -Version 7.0

param(
  [ValidateRange(1, 100)]
  [int]$Requests = 60,

  [ValidateRange(1, 20)]
  [int]$Concurrency = 3,

  [ValidateRange(1, 5)]
  [int]$Runs = 3,

  [ValidateRange(1, 30000)]
  [int]$MaxP95Ms = 600,

  [ValidateRange(0, 100)]
  [double]$MaxRejectionPct = 5
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$projectDirectory = $PSScriptRoot
$project = Join-Path $projectDirectory "CapacityTesting.csproj"
$application = Join-Path $projectDirectory "bin\Release\net10.0\CapacityTesting.dll"
$processes = [System.Collections.Generic.List[System.Diagnostics.Process]]::new()
$configuration = Get-Content (Join-Path $projectDirectory "appsettings.json") -Raw | ConvertFrom-Json
$maxConcurrency = [int]$configuration.CapacityOptions.MaxConcurrency
$fakeChatClientOptions = $configuration.FakeChatClientOptions
$latencyMs = [int]$fakeChatClientOptions.LatencyMs
if ($maxConcurrency -lt 1 -or $latencyMs -lt 1) {
  throw "This comparison requires positive CapacityOptions:MaxConcurrency and FakeChatClientOptions:LatencyMs."
}
if ($fakeChatClientOptions.Scenario -ne "None") {
  throw "This fixed-latency capacity comparison requires FakeChatClientOptions:Scenario = None."
}

function Start-Application {
  param(
    [int]$Port,
    [string]$Replica
  )

  $arguments = "`"$application`" --environment Development --urls http://localhost:$Port --CapacityOptions:Replica $Replica " +
    "--CapacityOptions:MaxConcurrency $maxConcurrency --FakeChatClientOptions:Scenario $($fakeChatClientOptions.Scenario) " +
    "--FakeChatClientOptions:LatencyMs $latencyMs"
  # Separate files prevent the three processes from interleaving console fragments.
  $process = Start-Process -FilePath "dotnet" -ArgumentList $arguments `
    -WorkingDirectory $projectDirectory -NoNewWindow -PassThru `
    -RedirectStandardOutput (Join-Path $logDirectory "$Replica.log") `
    -RedirectStandardError (Join-Path $logDirectory "$Replica.stderr.log")
  $processes.Add($process)
  return $process
}

function Wait-UntilReady {
  param([string]$BaseUrl, [System.Diagnostics.Process]$Process)

  for ($attempt = 1; $attempt -le 40; $attempt++) {
    if ($Process.HasExited) { throw "API process exited before $BaseUrl became ready." }
    try {
      Invoke-WebRequest -Uri "$BaseUrl/health/ready" -TimeoutSec 2 | Out-Null
      return
    }
    catch {
      Start-Sleep -Milliseconds 250
    }
  }

  throw "$BaseUrl did not become ready."
}

function Invoke-Load {
  param(
    [string]$Name,
    [string[]]$BaseUrls,
    [int]$Run
  )

  $body = '{"message":"Explain API capacity in one sentence."}'
  foreach ($baseUrl in $BaseUrls) {
    $warmup = Invoke-WebRequest -Uri "$baseUrl/chat" -Method Post -Body $body `
      -ContentType "application/json" -SkipHttpErrorCheck -TimeoutSec 30
    if ($warmup.StatusCode -ne 200) { throw "Warmup failed at $baseUrl (status $($warmup.StatusCode))." }
  }

  $results = @()
  $total = [System.Diagnostics.Stopwatch]::StartNew()
  for ($batchStart = 1; $batchStart -le $Requests; $batchStart += $Concurrency) {
    $batchEnd = [Math]::Min($batchStart + $Concurrency - 1, $Requests)
    $urls = @($batchStart..$batchEnd | ForEach-Object {
      "$($BaseUrls[($_ - 1) % $BaseUrls.Count])/chat"
    })
    # Finish the entire burst before starting the next one.
    $results += Invoke-RequestBurst -Urls $urls -Body $body
  }
  $total.Stop()
  Get-LoadSummary -Name $Name -Run $Run -ApiReplicas $BaseUrls.Count -Results $results -Duration $total.Elapsed
}

function Invoke-RequestBurst {
  param(
    [string[]]$Urls,
    [string]$Body,
    [int]$TimeoutSeconds = 30
  )

  $Urls | ForEach-Object -Parallel {
    $ProgressPreference = "SilentlyContinue"
    $status = 0
    $content = ""
    $failure = ""
    $timer = [System.Diagnostics.Stopwatch]::StartNew()
    try {
      # HTTP errors are results; only requests that cannot complete become transport errors.
      $response = Invoke-WebRequest -Uri $_ -Method Post -Body $using:Body `
        -ContentType "application/json" -SkipHttpErrorCheck -TimeoutSec $using:TimeoutSeconds -ErrorAction Stop
      $status = [int]$response.StatusCode
      # PowerShell can return application/problem+json as bytes rather than text.
      $content = if ($response.Content -is [byte[]]) {
        [System.Text.Encoding]::UTF8.GetString($response.Content)
      } else { [string]$response.Content }
    }
    catch {
      $failure = $_.Exception.Message
    }
    finally {
      $timer.Stop()
    }
    [pscustomobject]@{
      Status = $status
      Milliseconds = $timer.Elapsed.TotalMilliseconds
      Body = $content
      Failure = $failure
    }
  } -ThrottleLimit $Urls.Count
}

function Get-LoadSummary {
  param(
    [string]$Name,
    [int]$Run,
    [int]$ApiReplicas,
    [object[]]$Results,
    [TimeSpan]$Duration
  )

  $classified = foreach ($result in $Results) {
    $replica = $null
    $apiLimited = $false
    $content = $null
    try {
      $content = $result.Body | ConvertFrom-Json
      if ($result.Status -eq 200 -and
          -not [string]::IsNullOrWhiteSpace($content.replica) -and
          -not [string]::IsNullOrWhiteSpace($content.answer)) {
        $replica = $content.replica
      }
      $apiLimited = $result.Status -eq 429 -and $content.title -eq "API capacity reached"
    }
    catch {
      # Unexpected/non-JSON bodies remain Other outcomes, not successful answers.
    }
    [pscustomobject]@{
      Milliseconds = $result.Milliseconds
      Replica = $replica
      ApiLimited = $apiLimited
      TransportError = $result.Status -eq 0
    }
  }

  $ordered = @($classified | Where-Object Replica | Sort-Object Milliseconds)
  $successes = $ordered.Count
  # Nearest rank, successful responses only. Compare raw values before rounding for display.
  $p50 = if ($successes -gt 0) { $ordered[[Math]::Ceiling($successes * 0.50) - 1].Milliseconds } else { $null }
  $p95 = if ($successes -gt 0) { $ordered[[Math]::Ceiling($successes * 0.95) - 1].Milliseconds } else { $null }
  $apiLimited = @($classified | Where-Object ApiLimited).Count
  $transportErrors = @($classified | Where-Object TransportError).Count
  $other = $Results.Count - $successes - $apiLimited - $transportErrors
  $rejectionPct = 100.0 * $apiLimited / $Results.Count
  $reasons = @()
  if ($successes -eq 0) { $reasons += "No successful responses" }
  if ($rejectionPct -gt $MaxRejectionPct) { $reasons += "API 429s exceed $MaxRejectionPct%" }
  if ($null -ne $p95 -and $p95 -gt $MaxP95Ms) { $reasons += "p95 exceeds $MaxP95Ms ms" }
  if ($transportErrors -gt 0) { $reasons += "$transportErrors transport error(s)" }
  if ($other -gt 0) { $reasons += "$other other failure(s)" }

  [pscustomobject]@{
    Scenario = $Name
    Run = $Run
    ApiReplicas = $ApiReplicas
    Requests = $Results.Count
    BurstSize = $Concurrency
    PermitsPerReplica = $maxConcurrency
    SimulatedLatencyMs = $latencyMs
    MaxP95Ms = $MaxP95Ms
    MaxRejectionPct = $MaxRejectionPct
    Successes = $successes
    Api429s = $apiLimited
    RejectionPct = [Math]::Round($rejectionPct, 1)
    TransportErrors = $transportErrors
    Other = $other
    SuccessRps = [Math]::Round($successes / $Duration.TotalSeconds, 1)
    IdealRps = [Math]::Round($ApiReplicas * $maxConcurrency * 1000.0 / $latencyMs, 1)
    P50Ms = if ($null -ne $p50) { [Math]::Round($p50, 1) } else { $null }
    P95Ms = if ($null -ne $p95) { [Math]::Round($p95, 1) } else { $null }
    TotalMs = [Math]::Round($Duration.TotalMilliseconds)
    Replicas = ($ordered | Group-Object Replica | ForEach-Object { "$($_.Name):$($_.Count)" }) -join ", "
    Verdict = if ($reasons.Count -eq 0) { "PASS" } else { "FAIL" }
    Reason = if ($reasons.Count -eq 0) { "All targets met" } else { $reasons -join "; " }
  }
}

function Get-ScenarioVerdict {
  param([object[]]$Measurements)

  $passed = @($Measurements | Where-Object Verdict -eq "PASS").Count
  [pscustomobject]@{
    Scenario = $Measurements[0].Scenario
    PassingRuns = "$passed/$($Measurements.Count)"
    TargetMet = if ($passed -eq $Measurements.Count) { "YES" } else { "NO" }
  }
}

function Show-LoadReport {
  param([object[]]$Measurements)

  $table = $Measurements | Format-Table `
    @{Label = "Replicas"; Expression = { $_.ApiReplicas }}, Run,
    @{Label = "OK"; Expression = { $_.Successes }},
    @{Label = "API429"; Expression = { $_.Api429s }},
    @{Label = "Reject%"; Expression = { $_.RejectionPct }},
    @{Label = "OK/s"; Expression = { $_.SuccessRps }},
    P50Ms, P95Ms,
    @{Label = "Errors"; Expression = { $_.TransportErrors + $_.Other }},
    Verdict -AutoSize | Out-String -Width 120
  Write-Host $table.TrimEnd()
  Write-Host "API429 = local admission. OK/s and latency count successes only."

  foreach ($group in ($Measurements | Group-Object Scenario)) {
    $decision = Get-ScenarioVerdict -Measurements $group.Group
    $reason = if ($decision.TargetMet -eq "YES") { "All targets met" } else {
      ($group.Group | Where-Object Verdict -eq "FAIL" | Select-Object -ExpandProperty Reason -Unique) -join "; "
    }
    $replicas = ($group.Group | ForEach-Object { $_.Replicas -split ", " } |
      Where-Object { $_ } | ForEach-Object { $_ -replace ':\d+$', '' } | Sort-Object -Unique) -join ", "
    if (!$replicas) { $replicas = "none" }
    Write-Host "$($group.Name): target met = $($decision.TargetMet) ($($decision.PassingRuns) runs passed) - $reason"
    Write-Host "  Served by: $replicas"
  }
}

# Tests dot-source the exact measurement/decision functions without launching APIs.
if ($MyInvocation.InvocationName -eq '.') { return }

try {
  dotnet build $project --configuration Release --nologo --verbosity quiet
  if ($LASTEXITCODE -ne 0) { throw "Build failed." }

  foreach ($port in 5089, 5090, 5091) {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $port)
    try { $listener.Start() }
    finally { $listener.Stop() }
  }

  $logDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ("capacity-demo-" + [Guid]::NewGuid().ToString("N"))
  New-Item -ItemType Directory -Path $logDirectory | Out-Null
  Write-Host "Fake capacity test: $Requests requests/run, bursts of $Concurrency; $Runs runs per configuration."
  Write-Host "Per replica: $maxConcurrency permit(s), $latencyMs ms fake latency. Warmup excluded."
  Write-Host "Teaching targets: API 429s <= $MaxRejectionPct%, successful p95 <= $MaxP95Ms ms, no other failures."
  Write-Host "Every run must pass. Details (CSV + replica logs): $logDirectory"

  Write-Host "Testing one replica..."
  $api1 = Start-Application -Port 5089 -Replica "api-1"
  Wait-UntilReady -BaseUrl "http://localhost:5089" -Process $api1
  $baseline = @(for ($run = 1; $run -le $Runs; $run++) {
    Invoke-Load -Name "One API replica" -BaseUrls @("http://localhost:5089") -Run $run
  })

  Write-Host "Testing three replicas..."
  $api2 = Start-Application -Port 5090 -Replica "api-2"
  $api3 = Start-Application -Port 5091 -Replica "api-3"
  Wait-UntilReady -BaseUrl "http://localhost:5090" -Process $api2
  Wait-UntilReady -BaseUrl "http://localhost:5091" -Process $api3
  $scaleOut = @(for ($run = 1; $run -le $Runs; $run++) {
    Invoke-Load -Name "Three API replicas" -BaseUrls @(
      "http://localhost:5089", "http://localhost:5090", "http://localhost:5091") -Run $run
  })

  $measurements = $baseline + $scaleOut
  $measurements | Export-Csv -Path (Join-Path $logDirectory "measurements.csv") -NoTypeInformation
  Show-LoadReport -Measurements $measurements
}
finally {
  foreach ($process in $processes) {
    if (!$process.HasExited) { Stop-Process -Id $process.Id }
    $process.WaitForExit()
    $process.Dispose()
  }
}
