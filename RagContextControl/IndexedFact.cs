namespace RagContextControl;

public sealed record IndexedFact(Fact Fact, ReadOnlyMemory<float> Vector);
