using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace ResiliencyMiddleware;

public static class SemanticCacheExtensions
{
  /// <summary>
  /// Adds a hybrid exact-plus-semantic prompt cache as the next stage in the pipeline.
  /// Identical prompts are matched exactly before embedding generation. Only new prompt
  /// text is embedded and compared with compatible cached prompts.
  /// </summary>
  public static ChatClientBuilder UseHybridPromptCache(
    this ChatClientBuilder builder,
    double similarityThreshold,
    TimeSpan cacheDuration,
    ILogger? logger = null)
  {
    return builder.Use((innerClient, services) =>
      new SemanticCachingChatClient(
        innerClient,
        (IEmbeddingGenerator<string, Embedding<float>>)services.GetService(typeof(IEmbeddingGenerator<string, Embedding<float>>))!,
        similarityThreshold,
        cacheDuration,
        logger));
  }
}
