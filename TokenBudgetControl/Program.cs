using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using FakeChatClientTool;
using CostControlMiddleware;
using Scalar.AspNetCore;
using Serilog;
using TokenBudgetControl;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>()!;

  FakeChatClient fakeChatClient = new(options);

  return fakeChatClient;
});

builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  TokenBudgetOptions options = configuration.GetSection("TokenBudgetOptions")
    .Get<TokenBudgetOptions>()!;
  ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();

  return services.GetRequiredService<FakeChatClient>()
    .AsBuilder()
      .UseTokenBudget(
        options.TokensPerWindow,
        options.Window,
        options.EstimatedOutputTokens,
        loggerFactory.CreateLogger("Cost.TokenBudget"))
    .Build();
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();
int httpRequestCount = 0;

app.MapPost("/chat", async (
  [FromBody] ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  int httpRequestId = Interlocked.Increment(ref httpRequestCount);
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST #{HttpRequestId}] {Prompt}", httpRequestId, request.Message);

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync([new(ChatRole.User, request.Message)],
      cancellationToken: cancellationToken);
    Log.Information("[HTTP RESPONSE #{HttpRequestId}] [200 OK] [FINISH REASON: {FinishReason}] {Answer}",
      httpRequestId, response.FinishReason?.ToString().ToLowerInvariant(), response.Text);

    return Results.Ok(new { answer = response.Text, finish_reason = response.FinishReason });
  }
  catch (TokenBudgetRejectedException exception)
  {
    Log.Warning(
      "[HTTP RESPONSE #{HttpRequestId}] [429 Too Many Requests] Rejected by API token budget — {Message}",
      httpRequestId,
      exception.Message);

    return Results.Problem(
      title: "The request was rejected by the API chat-token budget - the provider was not called.",
      detail: exception.Message,
      statusCode: StatusCodes.Status429TooManyRequests);
  }
})
  .WithName("Chat")
  .WithSummary("Reserve estimated chat tokens before provider work.")
  .WithDescription("Exhausted token budgets return 429 before the provider runs.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json")
  .ProducesProblem(StatusCodes.Status429TooManyRequests);

Log.Information("[CHAT CLIENT: FakeChatClient]");
Log.Information("[SCENARIO: {Scenario}]", app.Services.GetRequiredService<FakeChatClient>().Scenario);

app.Run();
