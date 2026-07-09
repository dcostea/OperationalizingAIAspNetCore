using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using FakeChatClientKit;
using Polly.Timeout;
using Scalar.AspNetCore;
using Serilog;
using ResiliencyMiddleware;
using System.ClientModel;
using ResiliencyTimeout;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClientOptions section is missing.");
  FakeChatClient client = new(options);
  return client;
});

// Pipeline order (outermost → innermost):
//   Timeout — bounds each individual attempt, so every retry is time-boxed
// Hybrid approach: MEAI chat-client middleware composition, Polly strategies inside.
// ResiliencyOptions is only needed here, so it is read directly from configuration
// instead of being registered as its own DI singleton.
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  ResiliencyOptions options = configuration.GetSection("ResiliencyOptions")
    .Get<ResiliencyOptions>() ?? throw new InvalidOperationException("ResiliencyOptions section is missing.");
  Microsoft.Extensions.Logging.ILogger timeoutLogger = services.GetRequiredService<ILoggerFactory>()
    .CreateLogger("Resilience.Timeout");
  return innerChatClient
    .AsBuilder()
      .UseTimeout(options.AttemptTimeout, timeoutLogger)
    .Build();
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  Log.Information("[STARTUP] Fake provider scenario: {Scenario}", app.Services.GetRequiredService<FakeChatClient>().Scenario);

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(request.Message,
      cancellationToken: cancellationToken);
    Log.Information("[OK] Chat request succeeded: {Answer}", response.Text);

    return Results.Ok(new { answer = response.Text });
  }
  catch (TimeoutRejectedException exception)
  {
    Log.Error("[TIMEOUT] Chat request timed out: {Message}", exception.Message);

    return Results.Problem(
      title: "The request timed out waiting for the AI provider.",
      detail: exception.Message,
      statusCode: StatusCodes.Status504GatewayTimeout);
  }
  catch (ClientResultException exception)
  {
    Log.Error("[PROVIDER ERROR] Chat request failed: {Message}", exception.Message);

    return Results.Problem(
      title: "The request failed.",
      detail: exception.Message,
      statusCode: exception.Status > 0 ? exception.Status : StatusCodes.Status500InternalServerError);
  }
})
  .WithName("Chat")
  .WithSummary("Send a prompt to the timeout-protected IChatClient.");

app.MapGet("/stats", (FakeChatClient fakeChatClient) => Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithSummary("Read the fake provider's call statistics.");

app.Run();
