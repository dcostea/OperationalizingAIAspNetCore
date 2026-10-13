using AIEndpointObservability;
using Microsoft.Extensions.AI;
using System.Diagnostics.Metrics;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class AIEndpointObservabilityTests
{
  public static TheoryData<ChatFinishReason, int> FinishReasons => new()
  {
    { ChatFinishReason.Length, 1 },
    { ChatFinishReason.Stop, 0 }
  };

  [Theory]
  [MemberData(nameof(FinishReasons))]
  public async Task TrackAsync_CountsOnlyTruncatedResponses(
    ChatFinishReason finishReason,
    int expectedMeasurementCount)
  {
    using Meter meter = new(TruncatedResponseTracker.MeterName);
    Counter<int> truncatedResponseCounter = meter.CreateCounter<int>(TruncatedResponseTracker.MetricName);
    using MeasurementCollector collector = new();
    TruncatedResponseTracker tracker = new(truncatedResponseCounter);
    DelegateChatClient client = new(_ => new ChatResponse(new ChatMessage(
      ChatRole.Assistant,
      "Response text."))
    {
      FinishReason = finishReason
    });

    ChatResponse response = await tracker.TrackAsync(
      [new ChatMessage(ChatRole.User, "prompt")],
      null,
      client,
      CancellationToken.None);

    Assert.Equal(expectedMeasurementCount, collector.Measurements.Count);
    Assert.Equal(finishReason, response.FinishReason);
  }

  private sealed class MeasurementCollector : IDisposable
  {
    private readonly MeterListener _listener = new();

    public MeasurementCollector()
    {
      _listener.InstrumentPublished = (instrument, listener) =>
      {
        if (instrument.Meter.Name == TruncatedResponseTracker.MeterName &&
            instrument.Name == TruncatedResponseTracker.MetricName)
        {
          listener.EnableMeasurementEvents(instrument);
        }
      };
      _listener.SetMeasurementEventCallback<int>((_, value, _, _) => Measurements.Add(value));
      _listener.Start();
    }

    public List<int> Measurements { get; } = [];

    public void Dispose() => _listener.Dispose();
  }

  private sealed class DelegateChatClient(Func<IEnumerable<ChatMessage>, ChatResponse> responseFactory) : IChatClient
  {
    public Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default) => Task.FromResult(responseFactory(messages));

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
  }
}
