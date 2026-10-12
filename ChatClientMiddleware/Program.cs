using ChatClientMiddleware;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddOpenApi();

WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

// AI Tools for FunctionCalling middleware
IList<AITool> tools =
[
  AIFunctionFactory.Create(AnnouncementTools.Approve),
  AIFunctionFactory.Create(AnnouncementTools.Publish)
];

app.MapPost("/shared-function", async Task<IResult> (
  ChatDomain.ChatRequest request,
  CancellationToken cancellationToken) =>
{
  Console.WriteLine("---");
  Log.Information("[SCENARIO] SharedFunction middleware only");

  using FakeAnnouncementChatClient fakeChatClient = new();

  // Add SharedFunction middleware
  using IChatClient chatClient = fakeChatClient.AsBuilder()
    .Use(SharedFunctionMiddleware.SanitizeInputAsync)
    .Build();

  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.User, request.Message)], cancellationToken: cancellationToken);
  return TypedResults.Ok(new { answer = response.Text });
})
  .WithName("SharedFunctionMiddleware")
  .WithSummary("Sanitize announcement input with SharedFunction middleware")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

app.MapPost("/response", async Task<IResult> (
  ChatDomain.ChatRequest request,
  CancellationToken cancellationToken) =>
{
  Console.WriteLine("---");
  Log.Information("[SCENARIO] Response middleware only");

  // Faking a chat client that will respond with a text containing an email address
  using FakeAnnouncementChatClient fakeChatClient = new(_ =>
    FakeAnnouncementChatClient.TextResponse(
      "The boss email is: finance@example.com. We can contact him for everything."));

  // Add Response middleware
  using IChatClient chatClient = fakeChatClient.AsBuilder()
    .Use(ResponseMiddleware.SanitizeOutputAsync, null)
    .Build();

  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.User, request.Message)], cancellationToken: cancellationToken);

  return TypedResults.Ok(new { answer = response.Text });
})
  .WithName("ResponseMiddleware")
  .WithSummary("Mask email addresses in provider output with Response middleware")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

app.MapPost("/function-calling", async Task<IResult> (
  ChatDomain.ChatRequest request,
  CancellationToken cancellationToken) =>
{
  Console.WriteLine("---");
  Log.Information("[SCENARIO] FunctionCalling middleware only");

  // Faking a chat client that will respond with a tool call for "Publish" when the user sends a message
  using FakeAnnouncementChatClient fakeChatClient = new(messages =>
    FakeAnnouncementChatClient.ToolCallResponse(nameof(AnnouncementTools.Publish),
      messages.Last(message => message.Role == ChatRole.User).Text));

  // Add FunctionCalling middleware
  using IChatClient chatClient = fakeChatClient.AsBuilder()
    .UseFunctionInvocation(configure: options =>
      options.FunctionInvoker = FunctionCallingMiddleware.EnforceApprovalAsync)
    .Build();

  ChatOptions options = new()
  {
    Instructions = "Approve the announcement before publishing. Return a short plain-text confirmation.",
    Tools = tools,
    AllowMultipleToolCalls = false
  };

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(
      [new(ChatRole.User, request.Message)], options, cancellationToken);
    return TypedResults.Ok(new { answer = response.Text });
  }
  catch (InvalidOperationException exception)
    when (exception.Message == FunctionCallingMiddleware.ApprovalRequiredMessage)
  {
    return TypedResults.Problem(
      statusCode: StatusCodes.Status409Conflict,
      title: "Publication denied",
      detail: exception.Message);
  }
})
  .WithName("FunctionCallingMiddleware")
  .WithSummary("Deny Publish without approval using FunctionCalling middleware")
  .Produces(StatusCodes.Status200OK, contentType: "application/json")
  .ProducesProblem(StatusCodes.Status409Conflict);

app.MapPost("/combined", async Task<IResult> (
  ChatDomain.ChatRequest request,
  CancellationToken cancellationToken) =>
{
  Console.WriteLine("---");
  Log.Information("[SCENARIO] SharedFunction + Response + FunctionCalling middleware");

  using FakeAnnouncementChatClient fakeChatClient = new(messages =>
  {
    string text = messages.Last(message => message.Role == ChatRole.User).Text!;
    int toolResults = messages.SelectMany(message => message.Contents)
      .OfType<FunctionResultContent>().Count();
    return toolResults switch
    {
      0 => FakeAnnouncementChatClient.ToolCallResponse(nameof(AnnouncementTools.Approve), text),
      1 => FakeAnnouncementChatClient.ToolCallResponse(nameof(AnnouncementTools.Publish), text),
      _ => FakeAnnouncementChatClient.TextResponse(
        "Contact finance@example.com for refund details.")
    };
  });

  // Add all three middleware forms
  using IChatClient chatClient = fakeChatClient.AsBuilder()
    .Use(SharedFunctionMiddleware.SanitizeInputAsync)
    .Use(ResponseMiddleware.SanitizeOutputAsync, null)
    .UseFunctionInvocation(configure: options =>
      options.FunctionInvoker = FunctionCallingMiddleware.EnforceApprovalAsync)
    .Build();

  ChatOptions options = new()
  {
    Instructions = "Approve the announcement before publishing. Return a short plain-text confirmation.",
    Tools = tools,
    AllowMultipleToolCalls = false
  };

  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.User, request.Message)], options, cancellationToken);
  return TypedResults.Ok(new { answer = response.Text });
})
  .WithName("CombinedMiddleware")
  .WithSummary("Compose all three chat-client middleware forms")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

app.Run();

namespace ChatClientMiddleware
{
  public partial class Program;
}
