using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;
using StructuredOutput;
using System.Text.Json;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  OpenAIClient client = new(configuration["OpenAI:ApiKey"]);
  return client.GetChatClient(configuration["OpenAI:ModelId"]).AsIChatClient();
});

builder.Services.AddOpenApi();

WebApplication app = builder.Build();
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

JsonElement triageSchema = JsonElement.Parse("""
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

  Log.Information("[STRUCTURE] GENERIC TYPE — schema generated from TriageResult");
  ChatResponse<TriageResult> response = await chatClient.GetResponseAsync<TriageResult>(
    [new(ChatRole.System, TriagePrompt), new(ChatRole.User, request.Message)],
    cancellationToken: cancellationToken);

  return TypedResults.Ok(response.Result);
})
  .WithName("GenericTypeTriage")
  .WithSummary("Generate typed ticket-triage output from a C# schema")
  .Produces<TriageResult>(StatusCodes.Status200OK)
  .ProducesProblem(StatusCodes.Status400BadRequest);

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

  Log.Information("[STRUCTURE] JSON SCHEMA — explicit schema without a C# response type");
  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.System, TriagePrompt), new(ChatRole.User, request.Message)],
    new ChatOptions
    {
      ResponseFormat = ChatResponseFormat.ForJsonSchema(triageSchema, "ticket_triage"),
      AdditionalProperties = new() { ["strict"] = true }
    },
    cancellationToken);

  return TypedResults.Ok(JsonElement.Parse(response.Text));
})
  .WithName("JsonSchemaTriage")
  .WithSummary("Generate ticket-triage output from an explicit JSON schema")
  .Produces<JsonElement>(StatusCodes.Status200OK)
  .ProducesProblem(StatusCodes.Status400BadRequest);

app.Run();

namespace StructuredOutput
{
  public partial class Program;
}
