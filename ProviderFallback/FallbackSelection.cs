namespace ProviderFallback;

public sealed record FallbackSelection(string Provider, string Location, bool FallbackUsed);
