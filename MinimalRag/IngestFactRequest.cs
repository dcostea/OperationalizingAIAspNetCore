namespace RagContextControl;

/// <summary>Represents one fact to embed and add to the knowledge index.</summary>
public sealed record IngestFactRequest(string Id, string Text);
