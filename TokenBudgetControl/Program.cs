using System.ClientModel;
using Microsoft.Extensions.AI;
using FakeChatClientTool;
using CostControlMiddleware;
using Scalar.AspNetCore;
using Serilog;
using TokenBudgetControl;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

// FakeChatClient
builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>()!;

  FakeChatClient client = new(options);

  return client;
});

// IChatClient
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

// uses concrete FakeChatClient, no UseTokenBudget middleware
app.MapPost("/chat/unprotected", (
  ChatDomain.ChatRequest request,
  FakeChatClient unprotectedChatClient,
  CancellationToken cancellationToken) => ChatAsync(request, unprotectedChatClient, cancellationToken))
  .WithName("UnprotectedChat")
  .WithDescription("Excess token demand reaches the provider and returns 429 with source: provider.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json")
  .ProducesProblem(StatusCodes.Status429TooManyRequests);

// uses IChatClient, including the UseTokenBudget middleware
app.MapPost("/chat/protected", (
  ChatDomain.ChatRequest request,
  IChatClient protectedChatClient,
  CancellationToken cancellationToken) => ChatAsync(request, protectedChatClient, cancellationToken))
  .WithName("ProtectedChat")
  .WithDescription("Excess estimated token demand returns 429 with source: api before the provider runs.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json")
  .ProducesProblem(StatusCodes.Status429TooManyRequests);

async Task<IResult> ChatAsync(
  ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken)
{
  int httpRequestId = Interlocked.Increment(ref httpRequestCount);
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST #{HttpRequestId}] {Prompt}", httpRequestId, request.Message);

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync([new(ChatRole.User, request.Message)],
      cancellationToken: cancellationToken);
    Log.Information("[HTTP RESPONSE #{HttpRequestId}] [200 OK] {Answer}",
      httpRequestId, response.Text);

    return Results.Ok(new { answer = response.Text, finish_reason = response.FinishReason });
  }
  catch (TokenBudgetRejectedException exception)
  {
    Log.Warning(
      "[HTTP RESPONSE #{HttpRequestId}] [429] API TOKEN BUDGET REJECTED", 
      httpRequestId);

    return Results.Problem(
      title: "The request was rejected by the API chat-token budget - the provider was not called.",
      detail: exception.Message,
      statusCode: StatusCodes.Status429TooManyRequests,
      extensions: new Dictionary<string, object?> { ["source"] = "api" });
  }
  catch (ClientResultException exception) when (exception.Status == StatusCodes.Status429TooManyRequests)
  {
    Log.Error(
      "[HTTP RESPONSE #{HttpRequestId}] [429] PROVIDER TOKEN LIMIT REJECTED — {Message}",
      httpRequestId,
      exception.Message);

    return Results.Problem(
      title: "The AI provider rejected the request with 429 Too Many Requests.",
      detail: exception.Message,
      statusCode: StatusCodes.Status429TooManyRequests,
      extensions: new Dictionary<string, object?> { ["source"] = "provider" });
  }
}

Log.Information("[CHAT CLIENT: FakeChatClient]");
Log.Information("[SCENARIO: {Scenario}]", app.Services.GetRequiredService<FakeChatClient>().Scenario);

app.Run();
