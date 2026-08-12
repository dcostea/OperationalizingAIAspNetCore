namespace SemanticPromptCache;

/// <summary>
/// Tuning knobs for the semantic cache stage. The threshold decides how close a paraphrase
/// must be (cosine similarity of the prompt embeddings) before a cached answer is reused.
/// </summary>
public sealed class SemanticCacheOptions
{
  public double SimilarityThreshold { get; set; } = 0.9;
  public TimeSpan CacheDuration { get; set; } = TimeSpan.FromMinutes(5);
}
