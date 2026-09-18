namespace SemanticResponseCache;

public sealed record SemanticCacheOptions(double SimilarityThreshold, TimeSpan CacheDuration);
