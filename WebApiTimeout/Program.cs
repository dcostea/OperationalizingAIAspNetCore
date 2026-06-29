using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using FakeChatClientKit;
using Scalar.AspNetCore;
using Serilog;
using WebApiTimeout;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));
builder.Services.AddOpenApi();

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

builder.Services.AddSingleton<ResilienceMiddleware>();

builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  ResilienceMiddleware middleware = services.GetRequiredService<ResilienceMiddleware>();

  return innerChatClient
    .AsBuilder()
    .Use(middleware.Timeout, null)
    .Build();
});

WebApplication app = builder.Build();

if (app.Environment.IsDevelopment())
{
  app.MapOpenApi();
  app.MapScalarApiReference();
}

app.UseHttpsRedirection();

app.MapPost("/chat", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  ResilientChatClientOptions resilientChatClientOptions,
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
  catch (TimeoutException exception)
  {
    logger.LogError("[FALLBACK TIMEOUT] Chat request timed out: {Message}", exception.Message);

    // Pattern — Fallback:
    // The per-attempt timeout fired. Instead of surfacing the error, we return a
    // canned fallback answer. This keeps the API contract intact for the caller
    // while teaching the fallback concept alongside the timeout.
    //
    // In production you would call a cheaper model, read from a cache, or return
    // a pre-written answer. Here we use a configurable string for simplicity.
    string fallback = resilientChatClientOptions.FallbackAnswer;

    return Results.Problem(
      title: "[TIMEOUT] — fallback answer returned.",
      detail: $"{exception.Message} Fallback: {fallback}",
      statusCode: StatusCodes.Status504GatewayTimeout);
  }
})
  .WithName("Chat")
  .WithTags("Chat")
  .WithSummary("Send a prompt to the timeout-protected IChatClient.")
  .WithDescription("The IChatClient is wrapped in a single timeout middleware strategy. When the provider exceeds AttemptTimeout the call is abandoned and a 504 Gateway Timeout is returned together with a pre-configured fallback answer, demonstrating the Fallback pattern as a companion to Timeout.");

app.MapGet("/stats",
  (FakeChatClient fakeChatClient) => Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithTags("Stats")
  .WithSummary("Returns live call statistics from the FakeChatClient.");

app.Run();
