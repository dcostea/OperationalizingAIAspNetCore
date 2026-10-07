using FakeChatClientTool;
using AIEndpointObservability;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Scalar.AspNetCore;
using Serilog;

const string GenAiSourceName = "OperationalizingAIAspNetCore.GenAI";

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

OpenTelemetryBuilder openTelemetry = builder.Services.AddOpenTelemetry()
  .ConfigureResource(resource => resource.AddService(builder.Environment.ApplicationName))
  .WithTracing(tracing => tracing
    .AddAspNetCoreInstrumentation(options =>
      options.Filter = context => !context.Request.Path.StartsWithSegments("/health"))
    .AddSource(GenAiSourceName)
    .AddConsoleExporter())
  .WithMetrics(metrics => metrics
    .AddAspNetCoreInstrumentation()
    .AddMeter(AiOperationalTelemetry.MeterName)
    .AddConsoleExporter());

if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
  openTelemetry.UseOtlpExporter();
}

builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>()!;
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  Microsoft.Extensions.Logging.ILogger operationalLogger = loggerFactory.CreateLogger("AI.Operations");

  Log.Information("[CHAT CLIENT: FakeChatClient]");

  return new FakeChatClient(options)
    .AsBuilder()
      .UseOpenTelemetry(
        loggerFactory,
        sourceName: GenAiSourceName,
        configure: telemetry => telemetry.EnableSensitiveData = false)
      .Use((messages, chatOptions, innerClient, cancellationToken) =>
        AiOperationalTelemetry.RecordAsync(
          messages,
          chatOptions,
          innerClient,
          operationalLogger,
          "fake",
          cancellationToken),
        null)
      .Use(ObservableDemoScenarioMiddleware.ApplyAsync, null)
    .Build();
});

builder.Services.AddOpenApi();

WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  ChatDomain.ChatRequest request,
  [FromQuery] string? scenario,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  string scenarioPrefix = scenario?.ToLowerInvariant() switch
  {
    "error" => "[DEMO:error] ",
    "fallback" => "[DEMO:fallback] ",
    _ => string.Empty
  };
  ChatResponse response = await chatClient.GetResponseAsync(
    [new ChatMessage(ChatRole.User, scenarioPrefix + request.Message)],
    cancellationToken: cancellationToken);

  return Results.Ok(new
  {
    answer = response.Text,
    finish_reason = response.FinishReason,
    fallback_tier = response.AdditionalProperties?["telemetry.fallback_tier"]
  });
})
  .WithName("ObservedChat")
  .WithSummary("Send a message to the observed chat client and receive a response.")
  .WithDescription("Send a message to the observed chat client and receive a response. Use the 'scenario' query parameter to trigger demo scenarios (e.g., 'error' or 'fallback').");

app.Run();
