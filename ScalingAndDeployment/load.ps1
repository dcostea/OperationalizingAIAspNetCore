param(
  [Parameter(Mandatory)]
  [string]$BaseUrl,

  [ValidateRange(1, 100)]
  [int]$Requests = 30,

  [ValidateRange(1, 20)]
  [int]$Concurrency = 6
)

$uri = "$($BaseUrl.TrimEnd('/'))/chat"
$body = @{ message = "Explain API capacity in one sentence." } | ConvertTo-Json -Compress
$pending = [System.Collections.Generic.Queue[int]]::new()
1..$Requests | ForEach-Object { $pending.Enqueue($_) }
$running = @()
$results = @()

while ($pending.Count -gt 0 -or $running.Count -gt 0) {
  while ($pending.Count -gt 0 -and $running.Count -lt $Concurrency) {
	$number = $pending.Dequeue()
	$running += Start-ThreadJob -ArgumentList $number, $uri, $body -ScriptBlock {
	  param($Number, $Uri, $Body)
	  $timer = [System.Diagnostics.Stopwatch]::StartNew()
	  try {
		$response = Invoke-WebRequest -Uri $Uri -Method Post -ContentType "application/json" -Body $Body
		[pscustomobject]@{ Number = $Number; Status = [int]$response.StatusCode; Milliseconds = $timer.ElapsedMilliseconds }
	  }
	  catch {
		$status = if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { 0 }
		[pscustomobject]@{ Number = $Number; Status = $status; Milliseconds = $timer.ElapsedMilliseconds }
	  }
	}
  }

  $completed = $running | Where-Object State -In "Completed", "Failed"
  foreach ($job in $completed) {
	$results += Receive-Job $job
	Remove-Job $job
  }
  $running = @($running | Where-Object State -NotIn "Completed", "Failed")
  if ($completed.Count -eq 0) { Start-Sleep -Milliseconds 25 }
}

$ordered = $results | Sort-Object Milliseconds
$p50 = $ordered[[Math]::Floor(($ordered.Count - 1) * 0.50)].Milliseconds
$p95 = $ordered[[Math]::Floor(($ordered.Count - 1) * 0.95)].Milliseconds
$successes = @($results | Where-Object Status -eq 200).Count
$limited = @($results | Where-Object Status -eq 429).Count

[pscustomobject]@{
  Requests = $Requests
  Concurrency = $Concurrency
  Successes = $successes
  ProviderCapacityResponses = $limited
  OtherFailures = $Requests - $successes - $limited
  P50Milliseconds = $p50
  P95Milliseconds = $p95
} | Format-List
