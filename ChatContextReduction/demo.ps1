param(
  [string]$BaseUrl = "http://localhost:49321"
)

Write-Host "Optional off-camera replay; use Scalar for the lesson. This makes real model calls."
Write-Host "This clears each mode's shared history before replaying. Do not send other requests during the replay."

$turns = @(
  "My name is Morgan.",
  "I am planning an API reliability workshop.",
  "The workshop is in Seattle.",
  "It starts on Thursday.",
  "The audience already knows ASP.NET Core.",
  "What details do you remember about my workshop?"
)

foreach ($mode in @("Unreduced", "Trimmed", "Summarized")) {
  Write-Host "`n=== $mode ==="
  Invoke-RestMethod "$BaseUrl/chat/$mode" -Method Delete -TimeoutSec 60 -ErrorAction Stop | Out-Null

  foreach ($message in $turns) {
    $body = @{ message = $message } | ConvertTo-Json
    $response = Invoke-RestMethod "$BaseUrl/chat/$mode" -Method Post -ContentType "application/json" -Body $body -TimeoutSec 60 -ErrorAction Stop
    Write-Host ("stored={0}, sent={1}, storedChars={2}, sentChars={3}" -f $response.storedMessageCount, $response.sentMessageCount, $response.estimatedStoredCharacters, $response.estimatedSentCharacters)
  }

  Write-Host "Answer: $($response.answer)"
}

Write-Host "`nIn Scalar, use DELETE /chat/{mode} before repeating a mode; restart to clear all histories." -ForegroundColor DarkGray
