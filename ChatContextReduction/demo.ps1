param(
  [string]$BaseUrl = "https://localhost:49320"
)

$turns = @(
  "My name is Morgan.",
  "I am planning an API reliability workshop.",
  "The workshop is in Seattle.",
  "It starts on Thursday.",
  "The audience already knows ASP.NET Core.",
  "We should emphasize retries and timeouts.",
  "Lunch must include vegetarian choices.",
  "What details do you remember about my workshop?"
)

foreach ($mode in @("unreduced", "trimmed", "summarized")) {
  Write-Host "`n=== $mode ==="
  $conversationId = "demo-$mode"

  foreach ($message in $turns) {
	$body = @{ conversationId = $conversationId; message = $message } | ConvertTo-Json
	$response = Invoke-RestMethod "$BaseUrl/chat/$mode" -Method Post -ContentType "application/json" -Body $body -SkipCertificateCheck
	Write-Host ("stored={0}, sent={1}, storedChars={2}, sentChars={3}" -f $response.storedMessageCount, $response.sentMessageCount, $response.estimatedStoredCharacters, $response.estimatedSentCharacters)
  }

  Write-Host "Answer: $($response.answer)"
}

Write-Host "`nReset: rerun the script to replace these demo conversation histories, delete individual histories with DELETE /chat/{mode}/{conversationId}, or restart the API to clear all histories." -ForegroundColor DarkGray
