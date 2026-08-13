using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using System.ClientModel;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace AIEndpointObservability;

public static class AiOperationalTelemetry
{
  public const string MeterName = "OperationalizingAIAspNetCore.AI";

  private static readonly Meter Meter = new(MeterName);
  private static readonly Histogram<double> RequestDuration = Meter.CreateHistogram<double>(
    "ai.request.duration",
    unit: "s",
    description: "AI chat request duration.");
  private static readonly Counter<long> InputTokens = Meter.CreateCounter<long>(
    "ai.tokens.input",
    unit: "{token}",
    description: "Input tokens reported by the provider.");
  private static readonly Counter<long> OutputTokens = Meter.CreateCounter<long>(
    "ai.tokens.output",
    unit: "{token}",
    description: "Output tokens reported by the provider.");
  private static readonly Counter<long> Errors = Meter.CreateCounter<long>(
    "ai.requests.errors",
    unit: "{error}",
    description: "AI chat request errors.");
  private static readonly Counter<long> Fallbacks = Meter.CreateCounter<long>(
    "ai.fallback.count",
    unit: "{fallback}",
    description: "AI fallback responses by tier.");

  public static async Task<ChatResponse> RecordAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    ILogger logger,
    string provider,
    CancellationToken cancellationToken)
  {
    long startedTimestamp = Stopwatch.GetTimestamp();
    Activity? activity = Activity.Current;

    try
    {
      ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);
      string fallbackTier = GetFallbackTier(response.Text);
      TagList tags = CreateTags(provider, "success", fallbackTier);
      double elapsedSeconds = Stopwatch.GetElapsedTime(startedTimestamp).TotalSeconds;

      RequestDuration.Record(elapsedSeconds, tags);
      RecordUsage(response.Usage, tags);

      if (fallbackTier != "none")
      {
        Fallbacks.Add(1, tags);
      }

      response.AdditionalProperties ??= [];
      response.AdditionalProperties["telemetry.fallback_tier"] = fallbackTier;

      logger.LogInformation(
        "AI request completed. Provider: {Provider}; Outcome: {Outcome}; FallbackTier: {FallbackTier}; DurationMs: {DurationMs}; InputTokens: {InputTokens}; OutputTokens: {OutputTokens}; TraceId: {TraceId}; SpanId: {SpanId}",
        provider,
        "success",
        fallbackTier,
        elapsedSeconds * 1_000,
        response.Usage?.InputTokenCount,
        response.Usage?.OutputTokenCount,
        activity?.TraceId.ToString(),
        activity?.SpanId.ToString());

      return response;
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      double elapsedSeconds = Stopwatch.GetElapsedTime(startedTimestamp).TotalSeconds;
      RequestDuration.Record(elapsedSeconds, CreateTags(provider, "canceled", "none"));
      logger.LogInformation(
        "AI request canceled by caller. Provider: {Provider}; DurationMs: {DurationMs}; TraceId: {TraceId}; SpanId: {SpanId}",
        provider,
        elapsedSeconds * 1_000,
        activity?.TraceId.ToString(),
        activity?.SpanId.ToString());
      throw;
    }
    catch (Exception exception)
    {
      string outcome = ClassifyError(exception);
      double elapsedSeconds = Stopwatch.GetElapsedTime(startedTimestamp).TotalSeconds;
      TagList tags = CreateTags(provider, outcome, "none");
      RequestDuration.Record(elapsedSeconds, tags);
      Errors.Add(1, tags);

      logger.LogWarning(
        "AI request failed. Provider: {Provider}; Outcome: {Outcome}; DurationMs: {DurationMs}; TraceId: {TraceId}; SpanId: {SpanId}",
        provider,
        outcome,
        elapsedSeconds * 1_000,
        activity?.TraceId.ToString(),
        activity?.SpanId.ToString());
      throw;
    }
  }

  private static void RecordUsage(UsageDetails? usage, TagList tags)
  {
    if (usage?.InputTokenCount is long inputTokenCount)
    {
      InputTokens.Add(inputTokenCount, tags);
    }

    if (usage?.OutputTokenCount is long outputTokenCount)
    {
      OutputTokens.Add(outputTokenCount, tags);
    }
  }

  private static TagList CreateTags(string provider, string outcome, string fallbackTier) => new()
  {
    { "gen_ai.provider.name", provider },
    { "error.type", outcome },
    { "fallback.tier", fallbackTier }
  };

  private static string ClassifyError(Exception exception) => exception switch
  {
    ClientResultException { Status: 429 } => "rate_limited",
    ClientResultException { Status: >= 500 } => "provider_unavailable",
    ClientResultException => "provider_rejected",
    TimeoutException => "timeout",
    _ => "unexpected"
  };

  private static string GetFallbackTier(string responseText) => responseText switch
  {
    string text when text.StartsWith("[FALLBACK: TIER 1]", StringComparison.Ordinal) => "cache",
    string text when text.StartsWith("[FALLBACK: TIER 2]", StringComparison.Ordinal) => "secondary",
    string text when text.StartsWith("[FALLBACK: TIER 3]", StringComparison.Ordinal) => "static",
    _ => "none"
  };
}
