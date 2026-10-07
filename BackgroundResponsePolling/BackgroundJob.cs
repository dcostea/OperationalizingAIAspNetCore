using Microsoft.Extensions.AI;

sealed record BackgroundJob(
  int RequestId,
  string Provider,
  ResponseContinuationToken? ContinuationToken,
  string? Text);
