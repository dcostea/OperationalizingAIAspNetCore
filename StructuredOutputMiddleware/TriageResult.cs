using System.Text.Json.Serialization;

namespace StructuredOutputMiddleware;

/// <summary>A category and a short summary of a support ticket.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TriageResult
{
  public required string Category { get; init; }
  public required string Summary { get; init; }
}
