using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using FakeChatClientKit;
using Polly.Timeout;
using Scalar.AspNetCore;
using Serilog;
using WebApiTimeout;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClient").Get<FakeChatClientOptions>() ?? new FakeChatClientOptions();
  FakeChatClient fakeChatClient = new(options);

  return fakeChatClient;
});

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  ResilientChatClientOptions resilientChatClientOptions = configuration.GetSection("ResilientChatClient").Get<ResilientChatClientOptions>() ?? new ResilientChatClientOptions();

  return resilientChatClientOptions;
});

builder.Services.AddChatClient(services =>
{
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  ResilientChatClientOptions resilientChatClientOptions = services.GetRequiredService<ResilientChatClientOptions>();
  ResilientChatClient resilientChatClient = new(innerChatClient, resilientChatClientOptions, loggerFactory);

  return resilientChatClient;
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  ILogger<Program> logger,
  CancellationToken cancellationToken) =>
{
  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(
      request.Message,
      cancellationToken: cancellationToken);
    logger.LogInformation("[OK] Chat request succeeded: {Answer}", response.Text);

    return Results.Ok(new { answer = response.Text });
  }
  catch (TimeoutRejectedException exception)
  {
    logger.LogError("[TIMEOUT] Chat request timed out: {Message}", exception.Message);

    // The per-attempt timeout fired. There is no retry or fallback at this stage,
    // so we surface it honestly as 504 Gateway Timeout.
    return Results.Problem(
      title: "The request timed out waiting for the AI provider.",
      detail: exception.Message,
      statusCode: StatusCodes.Status504GatewayTimeout);
  }
})
  .WithName("Chat")
  .WithTags("Chat")
  .WithSummary("Send a prompt to the timeout-protected IChatClient.")
  .WithDescription("The IChatClient is wrapped in a single Polly timeout strategy. When the provider exceeds AttemptTimeout the call is abandoned and a 504 Gateway Timeout is returned.");

app.MapGet("/stats",
  (FakeChatClient fakeChatClient) => Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithTags("Stats")
  .WithSummary("Read the fake provider's call statistics.");

app.Run();
