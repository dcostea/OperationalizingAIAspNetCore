using ChatClientMiddleware;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;
using System.Text.Json.Serialization;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddChatClient(new FakeAnnouncementChatClient())
  .Use(ChatClientSharedFunctionMiddleware.ProtectInputAsync)
  .Use(ChatClientResponseMiddleware.ValidateOutputAsync, null)
  .UseFunctionInvocation(configure: options =>
    options.FunctionInvoker = ChatClientFunctionCallingMiddleware.ConstrainAndAuditAsync);

builder.Services.ConfigureHttpJsonOptions(options =>
  options.SerializerOptions.Converters.Add(new JsonStringEnumConverter<AnnouncementScenario>()));
builder.Services.AddOpenApi();

WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

IList<AITool> tools =
[
  AIFunctionFactory.Create(AnnouncementTools.Preview),
  AIFunctionFactory.Create(AnnouncementTools.Publish)
];

app.MapPost("/chat", async Task<IResult> (
  ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken,
  AnnouncementScenario scenario = AnnouncementScenario.Normal) =>
{
  if (string.IsNullOrWhiteSpace(request.Message) || !Enum.IsDefined(scenario))
  {
    return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
      title: "Invalid request", detail: "Provide announcement text and a listed demo scenario.");
  }

  ChatOptions options = new()
  {
    Instructions = "Preview, then publish the same announcement text. Return a short plain-text confirmation.",
    Tools = tools,
    AllowMultipleToolCalls = false,
    AdditionalProperties = new() { [FakeAnnouncementChatClient.ScenarioPropertyName] = scenario }
  };

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(
      [new(ChatRole.User, request.Message)], options, cancellationToken);
    string outputValidationOutcome = (string)response.AdditionalProperties![
      ChatClientResponseMiddleware.OutcomePropertyName]!;
    string? outputValidationViolation = response.AdditionalProperties[
      ChatClientResponseMiddleware.ViolationPropertyName] as string;

    return TypedResults.Ok(new AnnouncementResponse(
      response.Text, outputValidationOutcome, outputValidationViolation));
  }
  catch (ArgumentException exception)
  {
    return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
      title: "Invalid request", detail: exception.Message);
  }
  catch (InvalidOperationException exception)
  {
    return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
      title: "Publication denied", detail: exception.Message);
  }
})
  .WithName("Chat")
  .WithSummary("Preview and simulate publishing an announcement through chat-client middleware")
  .Produces<AnnouncementResponse>(StatusCodes.Status200OK, contentType: "application/json")
  .ProducesProblem(StatusCodes.Status400BadRequest)
  .ProducesProblem(StatusCodes.Status409Conflict);

app.Run();

namespace ChatClientMiddleware
{
  public partial class Program;
}
