using System.Collections.Concurrent;
using System.Diagnostics;
using FakeChatClientTool;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;

const string GenAiSourceName = "OperationalizingAIAspNetCore.GenAI";

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));
builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClientOptions section is missing.");
  return new FakeChatClient(options);
});
builder.Services.AddSingleton<TelemetrySnapshot>();
builder.Services.AddSingleton(serviceProvider =>
{
  TelemetrySnapshot snapshot = serviceProvider.GetRequiredService<TelemetrySnapshot>();
  ActivityListener listener = new()
  {
    ShouldListenTo = source => source.Name == GenAiSourceName,
    Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
    ActivityStopped = snapshot.Record
  };
  ActivitySource.AddActivityListener(listener);
  return listener;
});
builder.Services.AddChatClient(services =>
{
  _ = services.GetRequiredService<ActivityListener>();
  FakeChatClient innerClient = services.GetRequiredService<FakeChatClient>();
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  return innerClient
    .AsBuilder()
    .UseOpenTelemetry(
      loggerFactory,
      sourceName: GenAiSourceName,
      configure: telemetry => telemetry.EnableSensitiveData = false)
    .Build();
});
builder.Services.AddOpenApi();

WebApplication app = builder.Build();
app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  [FromBody] ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  ChatResponse response = await chatClient.GetResponseAsync(
    [new ChatMessage(ChatRole.User, request.Message)],
    cancellationToken: cancellationToken);

  return Results.Ok(new { answer = response.Text, finish_reason = response.FinishReason });
})
  .WithName("ObservedChat")
  .WithSummary("Send a prompt through an OpenTelemetry-instrumented IChatClient.");

app.MapGet("/telemetry", (TelemetrySnapshot snapshot) => Results.Ok(snapshot.Read()))
  .WithName("Telemetry")
  .WithSummary("Read recent GenAI span metadata captured without prompt or response content.");

app.MapGet("/stats", (FakeChatClient client) => Results.Ok(client.GetStats()));
app.Run();

public sealed class TelemetrySnapshot
{
  private readonly ConcurrentQueue<object> _activities = new();

  public void Record(Activity activity)
  {
    Dictionary<string, object?> tags = activity.TagObjects
      .Where(tag => !tag.Key.Contains("content", StringComparison.OrdinalIgnoreCase))
      .ToDictionary(tag => tag.Key, tag => tag.Value);

    _activities.Enqueue(new
    {
      activity.DisplayName,
      traceId = activity.TraceId.ToString(),
      spanId = activity.SpanId.ToString(),
      durationMs = Math.Round(activity.Duration.TotalMilliseconds, 1),
      status = activity.Status.ToString(),
      tags
    });

    while (_activities.Count > 20)
    {
      _activities.TryDequeue(out _);
    }
  }

  public object[] Read() => [.. _activities];
}

namespace AIEndpointObservability
{
  public partial class Program;
}
