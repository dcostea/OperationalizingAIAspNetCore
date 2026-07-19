param(
  [string]$BaseUrl = "https://localhost:49322"
)

$questions = @(
  "How should retries handle transient failures?",
  "How can I control token cost and reuse cached prompts?",
  "What is the weather forecast?",
  "Which database engine should I choose?"
)

foreach ($question in $questions) {
  $body = @{ message = $question } | ConvertTo-Json
  $response = Invoke-RestMethod "$BaseUrl/chat" -Method Post -ContentType "application/json" -Body $body -SkipCertificateCheck

  Write-Host "`nQuestion: $question"
  Write-Host ("Retrieved {0}/{1} facts ({2} context characters)" -f $response.retrievedFactCount, $response.totalFactCount, $response.retrievedContextCharacters)
  $response.retrievedFacts | ForEach-Object { Write-Host ("  {0}: {1} (score {2})" -f $_.id, $_.text, $_.score) }
}
