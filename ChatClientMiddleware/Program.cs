using ChatClientMiddleware;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

// OpenAIClient
builder.Services.AddKeyedChatClient("UNPROTECTED", services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  return new OpenAIClient(configuration["OpenAI:ApiKey"])
    .GetChatClient(configuration["OpenAI:ModelId"])
    .AsIChatClient()
    .AsBuilder()
    .UseFunctionInvocation()
    .Build();
});

// OpenAIClient with middleware
builder.Services.AddKeyedChatClient("PROTECTED", services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  return new OpenAIClient(configuration["OpenAI:ApiKey"])
    .GetChatClient(configuration["OpenAI:ModelId"])
    .AsIChatClient()
    .AsBuilder()
    // SharedFunction - prepare layer (outermost)
    .Use(SharedFunctionMiddleware.SanitizeInputAsync)
    // Response - handle layer
    .Use(ResponseMiddleware.SanitizeOutputAsync, null)
    // FunctionCalling - invoke layer (innermost)
    .UseFunctionInvocation(loggerFactory: null, configure: options =>
      options.FunctionInvoker = FunctionCallingMiddleware.RestrictSendEmailAsync)
    .Build();
});
builder.Services.AddOpenApi();

WebApplication app = builder.Build();
app.MapOpenApi();
app.MapScalarApiReference();

const string Instructions = """
  If the user asks to send an email, call SendEmail once and report its result.
  Otherwise, repeat the user's message, then append exactly this sentence:
  Contact support@example.com for help.
  """;

ChatOptions chatOptions = new()
{
  Tools = [AIFunctionFactory.Create(EmailTools.SendEmail)],
  Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None }
};

app.MapPost("/unprotected", async Task<IResult> (
  ChatDomain.ChatRequest request,
  [FromKeyedServices("UNPROTECTED")] IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST] POST /unprotected");

  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.System, Instructions), new(ChatRole.User, request.Message)],
    chatOptions,
    cancellationToken: cancellationToken);

  Log.Information("[HTTP RESPONSE] POST /unprotected — 200 OK");
  return TypedResults.Ok(new { answer = response.Text });
})
  .WithName("UnprotectedChat")
  .WithSummary("Show exposed email addresses and unrestricted SendEmail calls")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

app.MapPost("/protected", async Task<IResult> (
  ChatDomain.ChatRequest request,
  [FromKeyedServices("PROTECTED")] IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST] POST /protected");

  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.System, Instructions), new(ChatRole.User, request.Message)],
    chatOptions,
    cancellationToken: cancellationToken);

  Log.Information("[HTTP RESPONSE] POST /protected — 200 OK");
  return TypedResults.Ok(new { answer = response.Text });
})
  .WithName("ProtectedChat")
  .WithSummary("Mask email addresses and restrict SendEmail calls to .org recipients")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

app.Run();

namespace ChatClientMiddleware
{
  public partial class Program;
}
