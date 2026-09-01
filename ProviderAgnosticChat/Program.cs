using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using ProviderAgnosticChat;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  Log.Information("[CHAT CLIENT: {ChatClient}]", ChatClientFactory.GetLabel(configuration));

  return ChatClientFactory.Create(configuration);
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
    [new(ChatRole.User, request.Message)],
    cancellationToken: cancellationToken);

  return Results.Ok(new
  {
    answer = response.Text,
    finish_reason = response.FinishReason
  });
})
  .WithName("Chat")
  .WithSummary("Send a prompt through the configured IChatClient provider.");

app.Run();
