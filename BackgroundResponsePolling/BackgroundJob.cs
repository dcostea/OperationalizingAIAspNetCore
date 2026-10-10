using Microsoft.Extensions.AI;

sealed record BackgroundJob(
  ResponseContinuationToken? ContinuationToken,
  string? Text);
