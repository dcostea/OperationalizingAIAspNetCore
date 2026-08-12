using Microsoft.Extensions.AI;

namespace ResiliencyMiddleware;

internal sealed record SemanticCacheEntry(
  string Prompt,
  Embedding<float> Embedding,
  ChatResponse Response,
  DateTimeOffset ExpiresAt);
