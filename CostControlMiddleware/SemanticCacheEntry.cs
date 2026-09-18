using Microsoft.Extensions.AI;

namespace CostControlMiddleware;

internal sealed record SemanticCacheEntry(
  string Prompt,
  Embedding<float> Embedding,
  string Answer,
  DateTimeOffset ExpiresAt);
