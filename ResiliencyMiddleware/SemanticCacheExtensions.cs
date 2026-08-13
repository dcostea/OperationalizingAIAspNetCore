using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace ResiliencyMiddleware;

public static class SemanticCacheExtensions
{
  public static IChatClient UseHybridPromptCache(
    this IChatClient client,
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    double similarityThreshold,
    TimeSpan cacheDuration,
    ILogger? logger = null)
  {
    ArgumentNullException.ThrowIfNull(client);
    ArgumentNullException.ThrowIfNull(embeddingGenerator);

    return new SemanticCachingChatClient(
      client,
      embeddingGenerator,
      similarityThreshold,
      cacheDuration,
      logger);
  }
}
