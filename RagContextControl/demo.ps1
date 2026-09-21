param(
  [string]$BaseUrl = "http://localhost:49323"
)

Write-Host "Use Scalar for the lesson. Optional replay makes real embedding and chat calls."
Write-Host "Restart first. Existing IDs return 409 without another embedding call."
Write-Host "TopK limits facts, not tokens. No matches still calls chat."

$facts = @(
  @{ id = "retries"; text = "Retries should target transient failures and use exponential backoff rather than retrying every error." },
  @{ id = "timeouts"; text = "Each AI provider attempt needs a timeout so slow calls do not consume server resources indefinitely." },
  @{ id = "token-budget"; text = "Token budgets and maximum output limits make AI endpoint cost predictable before provider quota is exhausted." },
  @{ id = "prompt-cache"; text = "Caching repeated prompts can reduce provider calls, latency, and token cost when the same context is safe to reuse." },
  @{ id = "streaming"; text = "Streaming improves time to first token, but the API must handle cancellation when the caller disconnects." },
  @{ id = "prompt-injection"; text = "Treat retrieved content as untrusted data and validate model output to reduce prompt-injection risk." },
  @{ id = "telemetry"; text = "Capture request latency, token usage, failures, and model metadata with structured logs and OpenTelemetry." },
  @{ id = "scaling"; text = "AI APIs should scale using measured concurrency and provider limits rather than CPU utilization alone." },
  @{ id = "weather"; text = "The sample weather station reports sunny conditions and a temperature of 24 degrees Celsius." }
)

Write-Host "[INGEST] One fact per request"
foreach ($fact in $facts) {
  $body = $fact | ConvertTo-Json
  $response = Invoke-RestMethod "$BaseUrl/ingest" -Method Post -ContentType "application/json" -Body $body -TimeoutSec 60 -ErrorAction Stop
  Write-Host ("[INGEST] fact={0}; indexed={1}" -f $response.id, $response.totalFactCount)
}

$questions = @(
  "How should retries handle transient failures?",
  "How can I control token cost and reuse cached prompts?",
  "What is the weather forecast?",
  "Which database engine should I choose?"
)

$requestNumber = 0
foreach ($question in $questions) {
  $requestNumber++
  Write-Host ("`n[HTTP REQUEST #{0}] {1}" -f $requestNumber, $question)
  $body = @{ message = $question } | ConvertTo-Json
  $response = Invoke-RestMethod "$BaseUrl/chat" -Method Post -ContentType "application/json" -Body $body -TimeoutSec 60 -ErrorAction Stop

  Write-Host ("[HTTP RESPONSE #{0}] selected={1}/{2}; contextChars={3}" -f $requestNumber, $response.retrievedFactCount, $response.totalFactCount, $response.retrievedContextCharacters)
  $response.retrievedFacts | ForEach-Object { Write-Host ("  {0}: {1} (score {2})" -f $_.id, $_.text, $_.score) }
}

Write-Host "`nReset: stop and restart the API to clear the process-local fact index." -ForegroundColor DarkGray
