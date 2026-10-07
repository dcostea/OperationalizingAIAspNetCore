namespace BackgroundResponseStreaming;

public sealed record FakeBackgroundChatClientOptions(
  int CompletionDelayMs,
  int StreamingChunkSize);
