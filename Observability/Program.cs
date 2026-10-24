using FakeChatClientTool;
using Observability;
using Microsoft.Extensions.AI;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Scalar.AspNetCore;
using Serilog;
using System.Diagnostics.Metrics;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

const string GenAiSourceName = "OperationalizingAIAspNetCore.GenAI";

builder.Services.AddOpenTelemetry()
  .ConfigureResource(resource => resource.AddService(builder.Environment.ApplicationName))
  .WithTracing(tracing => tracing
    .AddAspNetCoreInstrumentation(options =>
      options.Filter = context => context.Request.Path == "/chat")
    .AddSource(GenAiSourceName)
    .AddConsoleExporter())
  .WithMetrics(metrics => metrics
    .AddMeter(GenAiSourceName)
    .AddMeter(TruncatedResponseMetricMiddleware.MeterName)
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
    .Create(TruncatedResponseMetricMiddleware.MeterName)
    .CreateCounter<int>(
      TruncatedResponseMetricMiddleware.MetricName,
      description: "AI responses truncated by the output limit.");
  TruncatedResponseMetricMiddleware truncatedResponseMetric = new(truncatedResponseCounter);

  Log.Information("[CHAT CLIENT: FakeChatClient]");

  var client = new FakeChatClient(options)
    .AsBuilder()
      .UseOpenTelemetry(
        loggerFactory,
        sourceName: GenAiSourceName,
        configure: telemetry => telemetry.EnableSensitiveData = false)
      .Use(truncatedResponseMetric.InvokeAsync, null)
    .Build();

  return client;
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
    new ChatOptions { MaxOutputTokens = 5 },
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
