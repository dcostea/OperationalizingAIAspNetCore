$baseUrl = "https://localhost:49482"

function Invoke-Chat {
  param([string]$Label, [string]$Message)

  Write-Host "`n--- $Label ---"
  $body = @{ message = $Message } | ConvertTo-Json

  try {
	$response = Invoke-RestMethod -Uri "$baseUrl/chat" -Method Post `
	  -ContentType "application/json" -Body $body -SkipCertificateCheck -ErrorAction Stop
	Write-Host "[200 OK] answer='$($response.answer)' finishReason=$($response.finish_reason)" -ForegroundColor Green
  }
  catch {
	$statusCode = $_.Exception.Response?.StatusCode.value__ ?? "ERR"
	$errorBody = $_.ErrorDetails.Message | ConvertFrom-Json -ErrorAction SilentlyContinue
	Write-Host "[$statusCode] $($errorBody.title)" -ForegroundColor Yellow
  }
}

function Show-Stats {
  Write-Host "`n--- Provider stats ---"
  Invoke-RestMethod -Uri "$baseUrl/stats" -SkipCertificateCheck | Format-List
}

try {
  Invoke-RestMethod -Uri "$baseUrl/stats" -SkipCertificateCheck -ErrorAction Stop | Out-Null
}
catch {
  Write-Host "Start the API first: dotnet run --project TokenBudgetControl" -ForegroundColor Red
  exit 1
}

Write-Host "`n=== 1. CAP OUTPUT SIZE ===" -ForegroundColor Cyan
Invoke-Chat "Output-limited prompt" "Explain token budgets in enough detail to exceed the output limit."
Show-Stats

Write-Host "`n=== 2. REVISIT EXACT PROMPT CACHING ===" -ForegroundColor Cyan
Invoke-Chat "First request: cache miss" "repeat this answer"
Invoke-Chat "Second request: cache hit" "repeat this answer"
Write-Host "The second request does not increase TotalCalls." -ForegroundColor DarkGray
Show-Stats

Write-Host "`nWait 20 seconds for a fresh chat-token budget window..." -ForegroundColor DarkGray
Start-Sleep -Seconds 20

Write-Host "`n=== 3. EXHAUST THE LOCAL CHAT-TOKEN BUDGET ===" -ForegroundColor Cyan
1..4 | ForEach-Object {
  Invoke-Chat "Unique request $_" "unique prompt number $_"
}
Write-Host "The rejected request does not increase TotalCalls." -ForegroundColor DarkGray
Show-Stats
Write-Host "`nReset: stop and restart the API to clear the exact cache, token window, and provider counters." -ForegroundColor DarkGray