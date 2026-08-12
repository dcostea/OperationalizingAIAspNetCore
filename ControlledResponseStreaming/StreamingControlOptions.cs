namespace ControlledResponseStreaming;

/// <summary>
/// Operational controls for the streaming endpoint. Each value maps to one observable
/// behavior in the lesson: a stream deadline, a bounded buffer between producer and
/// consumer, and an artificial slow consumer that makes backpressure visible.
/// </summary>
public sealed class StreamingControlOptions
{
  public TimeSpan MaxStreamDuration { get; set; } = TimeSpan.FromSeconds(30);
  public int ChannelCapacity { get; set; } = 8;
  public int SlowConsumerDelayMs { get; set; } = 0;
}
