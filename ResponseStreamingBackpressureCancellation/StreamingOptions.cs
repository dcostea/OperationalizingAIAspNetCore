namespace ResponseStreamingBackpressureCancellation;

public sealed record StreamingOptions(
  int ChannelCapacity, 
  int SlowConsumerDelayMs);
