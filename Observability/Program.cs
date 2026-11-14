using FakeChatClientTool;
using Observability;
using Microsoft.Extensions.AI;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Scalar.AspNetCore;
using Serilog;
using System.Diagnostics.Metrics;
using OpenTelemetry.Logs;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Add OpenTelemetry structured logging.
builder.Logging.ClearProviders();
builder.Host.UseSerilog((ctx, cfg) => cfg
  .ReadFrom.Configuration(ctx.Configuration)
  .Enrich.FromLogContext(), writeToProviders: true);
builder.Logging.AddOpenTelemetry(logging =>
{
  logging.IncludeFormattedMessage = true;
  logging.IncludeScopes = true;
  logging.ParseStateValues = true;
  logging.AddConsoleExporter();
});

const string GenAiSourceName = "OperationalizingAIAspNetCore.GenAI";

// Add OpenTelemetry structured tracing, and metrics.
builder.Services.AddOpenTelemetry()
  .ConfigureResource(resource => resource.AddService(builder.Environment.ApplicationName))
  .WithTracing(tracing => tracing
    .AddAspNetCoreInstrumentation(options =>
      options.Filter = context => context.Request.Path == "/chat")
    .AddSource(GenAiSourceName)
    .AddConsoleExporter())
  .WithMetrics(metrics => metrics
    .AddMeter(GenAiSourceName)
    .AddMeter(TruncatedResponseMiddleware.MeterName)
    .AddConsoleExporter((_, reader) =>
    {
      reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 10_000;
      reader.TemporalityPreference = MetricReaderTemporalityPreference.Delta;
    }));

// Fake chat client
builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>()!;
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  
  IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
  Counter<int> truncatedResponseCounter = meterFactory
    .Create(TruncatedResponseMiddleware.MeterName)
    .CreateCounter<int>(
      TruncatedResponseMiddleware.MetricName,
      description: "AI responses truncated by the output limit.");
  TruncatedResponseMiddleware truncatedResponseMetric = new(truncatedResponseCounter);

  Log.Information("[CHAT CLIENT: FakeChatClient]");

  IChatClient client = new FakeChatClient(options)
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
  ILogger<Program> logger,
  CancellationToken cancellationToken) =>
{
  ChatResponse response = await chatClient.GetResponseAsync(
    [new ChatMessage(ChatRole.User, request.Message)],
    new ChatOptions { MaxOutputTokens = 5 },
    cancellationToken: cancellationToken);

  Log.Information("Chat completed with finish reason {FinishReason}", response.FinishReason);

  return Results.Ok(new
  {
    answer = response.Text,
    finish_reason = response.FinishReason
  });
})
  .WithName("ObservedChat")
  .WithSummary("Send a message through the observed chat client.");

app.Run();
