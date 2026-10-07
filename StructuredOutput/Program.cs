using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;
using StructuredOutputMiddleware;
using System.Text.Json;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  return new OpenAIClient(configuration["OpenAI:ApiKey"]!)
    .GetChatClient(configuration["OpenAI:ModelId"]!)
    .AsIChatClient();
})
  .Use(TriageResponseMiddleware.ValidateAsync, null);

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

WebApplication app = builder.Build();
app.UseExceptionHandler();
app.MapOpenApi();
app.MapScalarApiReference();

const string TriagePrompt = """
  Classify the support ticket and write a short summary.
  Return only JSON using this template, replacing the placeholders:
  {
    "category": "<Billing, Technical, Account, or Other>",
    "summary": "<one-sentence summary of the issue>"
  }
  Choose exactly one of the listed categories. Do not include Markdown or extra commentary.
  """;

app.MapPost("/generic_type", async Task<IResult> (
  ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  if (string.IsNullOrWhiteSpace(request.Message))
  {
    return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
      title: "Invalid request", detail: "Supply a nonblank support ticket.");
  }

  try
  {
    Log.Information("[STRUCTURE] GENERIC TYPE — schema generated from TriageResult");
    ChatResponse<TriageResult> response = await chatClient.GetResponseAsync<TriageResult>(
      [new(ChatRole.System, TriagePrompt), new(ChatRole.User, request.Message)],
      JsonSerializerOptions.Web,
      new ChatOptions { AdditionalProperties = new() { ["strict"] = true } },
      useJsonSchemaResponseFormat: true,
      cancellationToken: cancellationToken);

    return TypedResults.Ok(response.Result);
  }
  catch (InvalidStructuredOutputException exception)
  {
    return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway,
      title: "Invalid structured output", detail: exception.Message);
  }
})
  .WithName("GenericTypeTriage")
  .WithSummary("Structured output from a C# type")
  .WithDescription("GetResponseAsync<TriageResult> generates the schema from the C# type. Shared Response middleware validates output; response.Result supplies the typed result.")
  .Produces<TriageResult>(StatusCodes.Status200OK)
  .ProducesProblem(StatusCodes.Status400BadRequest)
  .ProducesProblem(StatusCodes.Status502BadGateway)
  .ProducesProblem(StatusCodes.Status500InternalServerError);

app.MapPost("/json_schema", async Task<IResult> (
  ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  if (string.IsNullOrWhiteSpace(request.Message))
  {
    return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
      title: "Invalid request", detail: "Supply a nonblank support ticket.");
  }

  try
  {
    JsonElement schema = JsonElement.Parse("""
      {
        "type": "object",
        "properties": {
          "category": { "type": "string" },
          "summary": { "type": "string" }
        },
        "required": ["category", "summary"],
        "additionalProperties": false
      }
      """);

    Log.Information("[STRUCTURE] JSON SCHEMA — explicit schema without a C# response type");
    ChatResponse response = await chatClient.GetResponseAsync(
      [new(ChatRole.System, TriagePrompt), new(ChatRole.User, request.Message)],
      new ChatOptions
      {
        ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, "ticket_triage"),
        AdditionalProperties = new() { ["strict"] = true }
      },
      cancellationToken);

    using JsonDocument document = JsonDocument.Parse(response.Text);
    return TypedResults.Ok(document.RootElement.Clone());
  }
  catch (InvalidStructuredOutputException exception)
  {
    return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway,
      title: "Invalid structured output", detail: exception.Message);
  }
})
  .WithName("JsonSchemaTriage")
  .WithSummary("Structured output from an explicit JSON schema")
  .WithDescription("The non-generic GetResponseAsync uses ChatOptions.ResponseFormat with a supplied JSON schema, without a C# response type. Shared Response middleware validates output; JsonDocument reads the accepted JSON object.")
  .Produces<JsonElement>(StatusCodes.Status200OK)
  .ProducesProblem(StatusCodes.Status400BadRequest)
  .ProducesProblem(StatusCodes.Status502BadGateway)
  .ProducesProblem(StatusCodes.Status500InternalServerError);

app.Run();

namespace StructuredOutput
{
  public partial class Program;
}
