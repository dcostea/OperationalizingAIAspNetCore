$baseUrl = "https://localhost:49480"
$body = '{"message":"Explain rate limiting."}'

function Invoke-Chat {
	param([string]$Path)

  try {
	Invoke-WebRequest -Uri "$baseUrl$Path" -Method Post `
	  -ContentType "application/json" -Body $body -SkipCertificateCheck -ErrorAction Stop | Out-Null
	Write-Host "200 OK" -ForegroundColor Green
	return $true
  }
  catch {
	$statusCode = $_.Exception.Response?.StatusCode.value__ ?? "ERR"
	Write-Host "$statusCode" -ForegroundColor Yellow
	return $false
  }
}

try {
  Invoke-RestMethod -Uri "$baseUrl/stats" -SkipCertificateCheck -ErrorAction Stop | Out-Null
}
catch {
  Write-Host "Start the API first: dotnet run --project RateLimiting" -ForegroundColor Red
  exit 1
}

Write-Host "`n=== 1. UNPROTECTED: retry until success ===" -ForegroundColor Cyan
Write-Host "The caller retries every provider 429. This loop has no retry limit." -ForegroundColor DarkGray
Write-Host "Press Ctrl+C to interrupt if it keeps running.`n" -ForegroundColor DarkGray

$attempt = 0
do {
  $attempt++
  Write-Host -NoNewline "attempt=$attempt  "
	$succeeded = Invoke-Chat "/chat/unprotected"
} until ($succeeded)

Write-Host "`nSending six more unprotected requests to show that every request reaches the provider." -ForegroundColor DarkGray
1..6 | ForEach-Object { Invoke-Chat "/chat/unprotected" | Out-Null }
Invoke-RestMethod -Uri "$baseUrl/stats" -SkipCertificateCheck | Format-List

Write-Host "`nWait 10 seconds for fresh provider and API windows..." -ForegroundColor DarkGray
Start-Sleep -Seconds 10

Write-Host "`n=== 2. PROTECTED: three requests per window ===" -ForegroundColor Cyan
Write-Host "Requests above the shared limit never reach the endpoint or provider.`n" -ForegroundColor DarkGray
1..5 | ForEach-Object { Invoke-Chat "/chat/protected" | Out-Null }
Invoke-RestMethod -Uri "$baseUrl/stats" -SkipCertificateCheck | Format-List
Write-Host "`nReset: stop and restart the API to clear provider counters and both fixed windows." -ForegroundColor DarkGray