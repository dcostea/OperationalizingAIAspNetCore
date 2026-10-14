using FakeChatClientTool;
using Observability;
using Microsoft.Extensions.AI;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Scalar.AspNetCore;
using Serilog;
using System.Diagnostics.Metrics;

const string GenAiSourceName = "OperationalizingAIAspNetCore.GenAI";

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddOpenTelemetry()
  .ConfigureResource(resource => resource.AddService(builder.Environment.ApplicationName))
  .WithTracing(tracing => tracing
    .AddAspNetCoreInstrumentation(options =>
      options.Filter = context => context.Request.Path == "/chat")
    .AddSource(GenAiSourceName)
    .SetSampler(new GenAiActivitySampler())
    .AddConsoleExporter())
  .WithMetrics(metrics => metrics
    .AddMeter(GenAiSourceName)
    .AddMeter(TruncatedResponseTracker.MeterName)
    .AddConsoleExporter((_, reader) =>
    {
      reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 10_000;
      reader.TemporalityPreference = MetricReaderTemporalityPreference.Delta;
    }));

builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>()!;
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();

  Counter<int> truncatedResponseCounter = meterFactory
    .Create(TruncatedResponseTracker.MeterName)
    .CreateCounter<int>(
      TruncatedResponseTracker.MetricName,
      description: "AI responses truncated by the output limit.");
  TruncatedResponseTracker truncatedResponseTracker = new(truncatedResponseCounter);

  Log.Information("[CHAT CLIENT: FakeChatClient]");

  return new FakeChatClient(options)
    .AsBuilder()
      .UseOpenTelemetry(
        loggerFactory,
        sourceName: GenAiSourceName,
        configure: telemetry => telemetry.EnableSensitiveData = false)
      .Use(truncatedResponseTracker.TrackAsync, null)
    .Build();
});

builder.Services.AddOpenApi();

WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  ChatResponse response = await chatClient.GetResponseAsync(
    [new ChatMessage(ChatRole.User, request.Message)],
    cancellationToken: cancellationToken);

  return Results.Ok(new
  {
    answer = response.Text,
    finish_reason = response.FinishReason
  });
})
  .WithName("ObservedChat")
  .WithSummary("Send a message through the observed chat client.");

app.Run();

sealed class GenAiActivitySampler() : Sampler
{
  public override SamplingResult ShouldSample(in SamplingParameters samplingParameters) =>
    samplingParameters.Name == "chat"
      ? new(SamplingDecision.RecordAndSample)
      : new(SamplingDecision.Drop);
}
