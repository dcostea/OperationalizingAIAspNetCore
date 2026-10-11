using Microsoft.Extensions.AI;

sealed record PollingResponse(
  ResponseContinuationToken? ContinuationToken,
  string? Text);
