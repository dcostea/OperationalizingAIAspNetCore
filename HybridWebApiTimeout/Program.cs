using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using FakeChatClientKit;
using Polly.Timeout;
using Scalar.AspNetCore;
using Serilog;
using HybridWebApiTimeout;
using HybridChatClientMiddleware;
using OpenAI;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClientOptions section is missing.");
  FakeChatClient fakeChatClient = new(options);

  return fakeChatClient;
});

// Pipeline order (outermost → innermost):
//   Timeout — bounds each individual provider call
// Hybrid approach: the composition is MEAI chat-client middleware (the AI seam),
// while the resilience semantics inside UseTimeout come from a Polly timeout strategy.
// ResiliencyOptions is only needed here, so it is read directly from configuration
// instead of being registered as its own DI singleton.
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  ResiliencyOptions options = configuration.GetSection("ResiliencyOptions")
    .Get<ResiliencyOptions>() ?? throw new InvalidOperationException("ResiliencyOptions section is missing.");
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  Microsoft.Extensions.Logging.ILogger timeoutLogger = loggerFactory.CreateLogger("Resilience.Timeout");

  return innerChatClient
    .AsBuilder()
      .UseTimeout(options.AttemptTimeout, timeoutLogger)
    .Build();
});

//////builder.Services.AddChatClient(services =>
//////{
//////  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
//////  string model = configuration["OpenAI:ModelId"] ?? throw new InvalidOperationException("OpenAI:ModelId configuration is missing.");
//////  string apiKey = configuration["OpenAI:ApiKey"] ?? throw new InvalidOperationException("OpenAI:ApiKey configuration is missing.");

//////  ResiliencyOptions options = configuration.GetSection("ResiliencyOptions")
//////    .Get<ResiliencyOptions>() ?? throw new InvalidOperationException("ResiliencyOptions section is missing.");
//////  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
//////  Microsoft.Extensions.Logging.ILogger timeoutLogger = loggerFactory.CreateLogger("Resilience.Timeout");

//////  return new OpenAIClient(apiKey)
//////    .GetChatClient(model)
//////    .AsIChatClient().AsBuilder()
//////      .UseTimeout(options.AttemptTimeout, timeoutLogger)
//////    .Build();
//////});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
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

    // The per-attempt timeout fired (Polly's TimeoutRejectedException). There is no retry
    // or fallback at this stage, so we surface it honestly as 504 Gateway Timeout.
    return Results.Problem(
      title: "The request timed out waiting for the AI provider.",
      detail: exception.Message,
      statusCode: StatusCodes.Status504GatewayTimeout);
  }
})
  .WithName("Chat")
  .WithSummary("Send a prompt to the timeout-protected IChatClient.");

app.MapGet("/stats", (FakeChatClient fakeChatClient) =>
    Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithSummary("Read the fake provider's call statistics.");

app.Run();
