using ChatClientMiddleware;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddChatClient(new FakeOrderChatClient())
  .Use(ChatClientSharedFunctionMiddleware.ProtectInputAsync)
  .Use(ChatClientResponseMiddleware.ValidateOutputAsync, null)
  .UseFunctionInvocation(configure: options =>
    options.FunctionInvoker = ChatClientFunctionCallingMiddleware.ConstrainAndAuditAsync);

builder.Services.AddOpenApi();

WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  ChatOptions options = new()
  {
    Instructions = "Use the available order tools, then give the final order status as plain text: Order ORD-... is now Reserved/Paid/Delivered/Refunded.",
    ToolMode = ChatToolMode.RequireAny,
    Tools =
    [
      AIFunctionFactory.Create(OrderTools.Reserve),
      AIFunctionFactory.Create(OrderTools.Pay),
      AIFunctionFactory.Create(OrderTools.Deliver),
      AIFunctionFactory.Create(OrderTools.Refund)
    ]
  };

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(
      [new(ChatRole.User, request.Message)],
      options,
      cancellationToken);

    object? guardrailViolation = null;
    response.AdditionalProperties?.TryGetValue("guardrail.violation", out guardrailViolation);
    return Results.Ok(new
    {
      answer = response.Text,
      guardrail_outcome = response.AdditionalProperties?["guardrail.outcome"],
      guardrail_violation = guardrailViolation
    });
  }
  catch (ArgumentOutOfRangeException exception)
  {
    return Results.Problem(
      title: "Invalid tool argument",
      detail: exception.Message,
      statusCode: StatusCodes.Status400BadRequest);
  }
  catch (ArgumentException exception)
  {
    return Results.Problem(
      title: "Invalid request",
      detail: exception.Message,
      statusCode: StatusCodes.Status400BadRequest);
  }
  catch (InvalidOperationException exception)
  {
    return Results.Problem(
      title: "Order operation denied",
      detail: exception.Message,
      statusCode: StatusCodes.Status409Conflict);
  }
})
  .WithName("Chat")
  .Produces(StatusCodes.Status200OK, contentType: "application/json")
  .ProducesProblem(StatusCodes.Status400BadRequest)
  .ProducesProblem(StatusCodes.Status409Conflict);

app.Run();

namespace ChatClientMiddleware
{
  public partial class Program;
}
