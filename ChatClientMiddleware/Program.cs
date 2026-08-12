using ChatClientMiddleware;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));
builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  string model = configuration["OpenAI:ModelId"]
    ?? throw new InvalidOperationException("OpenAI:ModelId configuration is missing.");
  string apiKey = configuration["OpenAI:ApiKey"]
    ?? throw new InvalidOperationException("OpenAI:ApiKey configuration is missing.");

  return new OpenAIClient(apiKey)
    .GetChatClient(model)
    .AsIChatClient()
    .AsBuilder()
    .Use(ChatClientSharedFunctionMiddleware.RedactEmailAsync)
    .Use(ChatClientResponseMiddleware.AddOperationalMetadataAsync, null)
    .UseFunctionInvocation(configure: options =>
      options.FunctionInvoker = ChatClientFunctionCallingMiddleware.ConstrainAndAuditAsync)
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
  ChatOptions options = new()
  {
    Instructions = "Use the available movement tools to execute the request, then summarize the result.",
    Tools =
    [
      AIFunctionFactory.Create(MovementTools.MoveForward),
      AIFunctionFactory.Create(MovementTools.MoveBackward),
      AIFunctionFactory.Create(MovementTools.Stop)
    ]
  };

  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.User, request.Message)],
    options,
    cancellationToken);

  return Results.Ok(new
  {
    answer = response.Text,
    received_at = response.AdditionalProperties?["middleware.received_at"],
    total_tokens = response.AdditionalProperties?["middleware.total_tokens"]
  });
})
  .WithName("Chat")
  .WithSummary("Run all three IChatClient middleware types around one tool-enabled request.");

app.Run();

namespace ChatClientMiddleware
{
  public partial class Program;
}
