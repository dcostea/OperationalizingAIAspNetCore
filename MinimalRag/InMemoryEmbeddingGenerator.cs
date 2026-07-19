using Microsoft.Extensions.AI;

namespace MinimalRag;

public sealed class InMemoryEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
  private static readonly string[][] SemanticDimensions =
  [
    ["retry", "retries", "transient", "failure", "failures", "resilience"],
    ["timeout", "timeouts", "latency", "slow", "deadline"],
    ["token", "tokens", "cost", "budget", "quota", "price"],
    ["cache", "caching", "cached", "reuse"],
    ["stream", "streaming", "chunk", "chunks", "response"],
    ["cancel", "cancellation", "disconnect", "abandon"],
    ["security", "injection", "untrusted", "validate", "validation"],
    ["telemetry", "trace", "tracing", "metric", "metrics", "logging", "observability"],
    ["deploy", "deployment", "scale", "scaling", "instance", "instances"],
    ["weather", "rain", "sunny", "temperature", "forecast"]
  ];

  private readonly EmbeddingGeneratorMetadata _metadata = new(
    providerName: "InMemory",
    defaultModelId: "course-keyword-embedding-v1",
    defaultModelDimensions: SemanticDimensions.Length);

  public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
    IEnumerable<string> values,
    EmbeddingGenerationOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    cancellationToken.ThrowIfCancellationRequested();

    GeneratedEmbeddings<Embedding<float>> embeddings =
    [
      .. values.Select(value => new Embedding<float>(CreateVector(value)))
    ];

    return Task.FromResult(embeddings);
  }

  public object? GetService(Type serviceType, object? serviceKey = null) =>
    serviceKey is not null
      ? null
      : serviceType == typeof(EmbeddingGeneratorMetadata)
        ? _metadata
        : serviceType.IsInstanceOfType(this)
          ? this
          : null;

  public void Dispose() { }

  private static float[] CreateVector(string value)
  {
    HashSet<string> words = value
      .ToLowerInvariant()
      .Split(
        [' ', ',', '.', '!', '?', ':', ';', '-', '/', '\r', '\n'],
        StringSplitOptions.RemoveEmptyEntries)
      .ToHashSet(StringComparer.Ordinal);

    float[] vector = new float[SemanticDimensions.Length];
    for (int dimension = 0; dimension < SemanticDimensions.Length; dimension++)
    {
      vector[dimension] = SemanticDimensions[dimension].Count(words.Contains);
    }

    return vector;
  }
}
