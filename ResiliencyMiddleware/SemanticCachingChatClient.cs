using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace ResiliencyMiddleware;

/// <summary>
/// Delegating chat client with a process-local hybrid prompt cache. It checks for an exact
/// prompt match first, then checks paraphrases before calling the provider.
///
/// Exact hits avoid both embedding and chat-provider calls. On an exact miss, the prompt is
/// embedded and compared with cached prompt embeddings. A score at or above the configured
/// threshold is a semantic hit and returns the cached response even though the text differs.
///
/// Deliberately simple for teaching: process-local, linear scan, no vector store, no
/// eviction beyond time-based expiry. The embedding call itself costs tokens; a semantic
/// lookup is not free, just far cheaper than a chat completion.
/// </summary>
public sealed class SemanticCachingChatClient(
  IChatClient innerClient,
  IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
  double similarityThreshold,
  TimeSpan cacheDuration,
  ILogger? logger = null) 
  : DelegatingChatClient(innerClient)
{
  private readonly SemanticCache _cache = new(cacheDuration);

  public override async Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    List<ChatMessage> messageList = [.. messages];
    string prompt = string.Join("\n", messageList.Select(message => $"{message.Role}:{message.Text}"));

    if (_cache.FindExact(prompt) is SemanticCacheEntry exactMatch)
    {
      logger?.LogInformation("[HYBRID PROMPT CACHE] EXACT HIT — cached prompt: {CachedPrompt}", exactMatch.Prompt);

      ChatResponse cachedResponse = new(exactMatch.Response.Messages)
      {
        ResponseId = exactMatch.Response.ResponseId,
        ConversationId = exactMatch.Response.ConversationId,
        ModelId = exactMatch.Response.ModelId,
        CreatedAt = exactMatch.Response.CreatedAt,
        FinishReason = exactMatch.Response.FinishReason,
        Usage = exactMatch.Response.Usage,
        ContinuationToken = exactMatch.Response.ContinuationToken,
        RawRepresentation = exactMatch.Response.RawRepresentation,
        AdditionalProperties = exactMatch.Response.AdditionalProperties is null
          ? []
          : new AdditionalPropertiesDictionary(exactMatch.Response.AdditionalProperties)
      };

      cachedResponse.AdditionalProperties["cacheKind"] = "exact";
      cachedResponse.AdditionalProperties["similarity"] = 1d;
      return cachedResponse;
    }

    Embedding<float> promptEmbedding = await embeddingGenerator.GenerateAsync(prompt, cancellationToken: cancellationToken);

    (SemanticCacheEntry Entry, double Similarity)? bestMatch = _cache.FindBestMatch(
      prompt,
      promptEmbedding.Vector.Span);

    if (bestMatch is { } match && match.Similarity >= similarityThreshold)
    {
      logger?.LogInformation(
        "[HYBRID PROMPT CACHE] SEMANTIC HIT with similarity {Similarity:0.000} (threshold {Threshold:0.000}) — cached prompt: {CachedPrompt}",
        match.Similarity,
        similarityThreshold,
        match.Entry.Prompt);

      ChatResponse cachedResponse = new(match.Entry.Response.Messages)
      {
        ResponseId = match.Entry.Response.ResponseId,
        ConversationId = match.Entry.Response.ConversationId,
        ModelId = match.Entry.Response.ModelId,
        CreatedAt = match.Entry.Response.CreatedAt,
        FinishReason = match.Entry.Response.FinishReason,
        Usage = match.Entry.Response.Usage,
        ContinuationToken = match.Entry.Response.ContinuationToken,
        RawRepresentation = match.Entry.Response.RawRepresentation,
        AdditionalProperties = match.Entry.Response.AdditionalProperties is null
          ? []
          : new AdditionalPropertiesDictionary(match.Entry.Response.AdditionalProperties)
      };

      cachedResponse.AdditionalProperties["cacheKind"] = "semantic";
      cachedResponse.AdditionalProperties["similarity"] = Math.Round(match.Similarity, 3);
      return cachedResponse;
    }

    logger?.LogInformation(
      "[HYBRID PROMPT CACHE] MISS — best similarity {Similarity:0.000} below threshold {Threshold:0.000}",
      bestMatch?.Similarity ?? 0,
      similarityThreshold);

    ChatResponse response = await base.GetResponseAsync(messageList, options, cancellationToken);

    if (response.FinishReason == ChatFinishReason.Stop)
    {
      _cache.Add(prompt, promptEmbedding, response);
    }

    response.AdditionalProperties ??= [];
    response.AdditionalProperties["cacheKind"] = "miss";
    response.AdditionalProperties["similarity"] = Math.Round(bestMatch?.Similarity ?? 0, 3);
    return response;
  }
}
