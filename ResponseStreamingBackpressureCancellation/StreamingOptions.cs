namespace ResponseStreamingBackpressureCancellation;

public sealed class StreamingOptions
{
  public int ChannelCapacity { get; set; }
  public int SlowConsumerDelayMs { get; set; }
}
