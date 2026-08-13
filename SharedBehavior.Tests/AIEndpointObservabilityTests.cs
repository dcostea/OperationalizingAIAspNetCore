using AIEndpointObservability;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class AIEndpointObservabilityTests
{
  [Fact]
  public async Task RecordAsync_Success_EmitsDurationUsageAndCorrelatedLog()
  {
    using MeasurementCollector collector = new();
    RecordingLogger logger = new();
    DelegateChatClient client = new(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "safe response"))
    {
      FinishReason = ChatFinishReason.Stop,
      Usage = new UsageDetails { InputTokenCount = 11, OutputTokenCount = 7, TotalTokenCount = 18 }
    });
    using Activity activity = new("test-request");
    activity.Start();

    await AiOperationalTelemetry.RecordAsync(
      [new ChatMessage(ChatRole.User, "private prompt")],
      null,
      client,
      logger,
      "fake",
      CancellationToken.None);

    Assert.Contains(collector.Measurements, measurement => measurement.Name == "ai.request.duration" && measurement.Tags["error.type"] == "success");
    Assert.Contains(collector.Measurements, measurement => measurement.Name == "ai.tokens.input" && measurement.Value == 11);
    Assert.Contains(collector.Measurements, measurement => measurement.Name == "ai.tokens.output" && measurement.Value == 7);
    Assert.Contains(logger.Entries, entry => entry.Properties["TraceId"] == activity.TraceId.ToString());
    Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("private prompt", StringComparison.Ordinal));
    Assert.DoesNotContain(collector.Measurements.SelectMany(measurement => measurement.Tags.Values), value => value == "private prompt");
  }

  [Fact]
  public async Task RecordAsync_ProviderError_EmitsStableErrorCategory()
  {
    using MeasurementCollector collector = new();
    DelegateChatClient client = new(_ => throw new FakeClientResultException("sensitive provider detail", 503));

    await Assert.ThrowsAsync<FakeClientResultException>(() => AiOperationalTelemetry.RecordAsync(
      [new ChatMessage(ChatRole.User, "prompt")],
      null,
      client,
      new RecordingLogger(),
      "fake",
      CancellationToken.None));

    MetricMeasurement error = Assert.Single(
      collector.Measurements,
      measurement => measurement.Name == "ai.requests.errors");
    Assert.Equal("provider_unavailable", error.Tags["error.type"]);
    Assert.DoesNotContain("sensitive provider detail", error.Tags.Values);
  }

  [Fact]
  public async Task RecordAsync_Fallback_EmitsSecondaryTier()
  {
    using MeasurementCollector collector = new();
    DelegateChatClient client = new(_ => new ChatResponse(new ChatMessage(
      ChatRole.Assistant,
      "[FALLBACK: TIER 2] Secondary provider response."))
    {
      FinishReason = ChatFinishReason.Stop
    });

    ChatResponse response = await AiOperationalTelemetry.RecordAsync(
      [new ChatMessage(ChatRole.User, "prompt")],
      null,
      client,
      new RecordingLogger(),
      "fake",
      CancellationToken.None);

    MetricMeasurement fallback = Assert.Single(
      collector.Measurements,
      measurement => measurement.Name == "ai.fallback.count");
    Assert.Equal("secondary", fallback.Tags["fallback.tier"]);
    Assert.Equal("secondary", response.AdditionalProperties?["telemetry.fallback_tier"]);
  }

  private sealed record MetricMeasurement(string Name, double Value, Dictionary<string, string?> Tags);

  private sealed class MeasurementCollector : IDisposable
  {
    private readonly MeterListener _listener = new();

    public MeasurementCollector()
    {
      _listener.InstrumentPublished = (instrument, listener) =>
      {
        if (instrument.Meter.Name == AiOperationalTelemetry.MeterName)
        {
          listener.EnableMeasurementEvents(instrument);
        }
      };
      _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Add(instrument, value, tags));
      _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Add(instrument, value, tags));
      _listener.Start();
    }

    public List<MetricMeasurement> Measurements { get; } = [];

    public void Dispose() => _listener.Dispose();

    private void Add<T>(Instrument instrument, T value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
      where T : struct
    {
      Dictionary<string, string?> tagValues = tags.ToArray()
        .ToDictionary(pair => pair.Key, pair => pair.Value?.ToString(), StringComparer.Ordinal);
      Measurements.Add(new MetricMeasurement(instrument.Name, Convert.ToDouble(value), tagValues));
    }
  }

  private sealed record LogEntry(string Message, Dictionary<string, string?> Properties);

  private sealed class RecordingLogger : ILogger
  {
    public List<LogEntry> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
      LogLevel logLevel,
      EventId eventId,
      TState state,
      Exception? exception,
      Func<TState, Exception?, string> formatter)
    {
      Dictionary<string, string?> properties = state is IEnumerable<KeyValuePair<string, object?>> values
        ? values.ToDictionary(pair => pair.Key, pair => pair.Value?.ToString(), StringComparer.Ordinal)
        : [];
      Entries.Add(new LogEntry(formatter(state, exception), properties));
    }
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
