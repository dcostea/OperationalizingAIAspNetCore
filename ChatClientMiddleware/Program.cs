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

  Log.Information("[CHAT CLIENT: OpenAI]");

  return new OpenAIClient(apiKey)
    .GetChatClient(model)
    .AsIChatClient();
})
  .Use(ChatClientSharedFunctionMiddleware.RedactEmailAsync)
  .Use(ChatClientResponseMiddleware.AddOperationalMetadataAsync, null)
  .UseFunctionInvocation(configure: options =>
    options.FunctionInvoker = ChatClientFunctionCallingMiddleware.ConstrainAndAuditAsync);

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

  try
  {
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
  }
  catch (ArgumentOutOfRangeException exception)
  {
    return Results.Problem(
      title: "Invalid tool argument",
      detail: exception.Message,
      statusCode: StatusCodes.Status400BadRequest);
  }
})
  .WithName("Chat")
  .WithSummary("Run all three IChatClient middleware forms around one tool-enabled request.");

app.Run();
