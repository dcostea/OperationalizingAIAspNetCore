using Microsoft.Extensions.AI;

namespace BackgroundResponseStreaming;

public sealed record StreamingResponse(
  ResponseContinuationToken? ContinuationToken,
  string Text,
  bool IsCompleted);
