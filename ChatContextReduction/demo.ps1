param(
  [string]$BaseUrl = "http://localhost:49321"
)

Write-Host "Use Scalar for the lesson. Optional replay makes real answer and summary calls."
Write-Host "Restart first. Use defaults: retained messages=6, summary threshold=4."
Write-Host "Full history stays stored; only sent input is reduced. Use one sequential caller."

$turns = @(
  "My name is Morgan.",
  "I am planning an API reliability workshop.",
  "The workshop is in Seattle.",
  "It starts on Thursday.",
  "The audience already knows ASP.NET Core.",
  "What details do you remember about my workshop?"
)

$requestNumber = 0
foreach ($mode in @("unreduced", "trimmed", "summarized")) {
  Write-Host "`n=== $mode ==="

  foreach ($message in $turns) {
    $requestNumber++
    Write-Host ("[HTTP REQUEST #{0}] {1}: {2}" -f $requestNumber, $mode, $message)
    $body = @{ message = $message } | ConvertTo-Json
    $response = Invoke-RestMethod "$BaseUrl/chat/$mode" -Method Post -ContentType "application/json" -Body $body -TimeoutSec 60 -ErrorAction Stop
    Write-Host ("[HTTP RESPONSE #{0}] storedMessages={1}, sentMessages={2}, storedChars={3}, sentChars={4}" -f $requestNumber, $response.storedMessageCount, $response.sentMessageCount, $response.estimatedStoredCharacters, $response.estimatedSentCharacters)
  }

  Write-Host "Answer: $($response.answer)"
}

Write-Host "`nRestart the API before repeating the walkthrough." -ForegroundColor DarkGray
