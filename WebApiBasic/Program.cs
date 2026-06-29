using FakeChatClientKit;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;
using System.Net;
using WebApiBasic.Models;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));
builder.Services.AddOpenApi();

// Register the fake provider as a single shared instance
builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClient")
    .Get<FakeChatClientOptions>() ?? new FakeChatClientOptions();
  return new FakeChatClient(options);
});

// Register the chat client (uses the fake provider)
builder.Services.AddChatClient(services =>
  services.GetRequiredService<FakeChatClient>());

WebApplication app = builder.Build();

Log.Information("WebApiBasic starting...");

app.MapOpenApi();
app.MapScalarApiReference();

app.MapPost("/chat", async (
  ChatRequest request,
  IChatClient client,
  CancellationToken cancellationToken) =>
{
  ChatMessage[] messages =
  [
    new ChatMessage(ChatRole.System, "You are a fake local chat service used for rate-limit demos."),
    new ChatMessage(ChatRole.User, request.Message)
  ];

  try
  {
    ChatResponse response = await client.GetResponseAsync(messages, cancellationToken: cancellationToken);

    return Results.Ok(new { response = response.Text ?? string.Empty });
  }
  catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
  {
    Log.Warning("Rate limit exceeded: {Message}", ex.Message);

    return Results.Problem(
      title: "[ERROR] — rate limit exceeded.",
      detail: $"{ex.Message}",
      statusCode: StatusCodes.Status429TooManyRequests);
  }
})
.WithName("Chat");

app.Run();
