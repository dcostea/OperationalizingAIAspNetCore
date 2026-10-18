using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;
using StructuredOutput;
using System.Text.Json;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));


// OpenAIClient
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

// Structured output prompt and schema
const string StructuredOutputPrompt = """
  Classify the support ticket and write a short summary.
  Return only JSON using this template, replacing the placeholders:
  {
    "category": "<Billing, Technical, Account, or Other>",
    "summary": "<one-sentence summary of the issue>"
  }
  Choose exactly one of the listed categories. Do not include Markdown or extra commentary.
  """;

// The output schema is derived from the C# type StructuredResult, but can also be specified explicitly.
JsonElement outputSchema = JsonElement.Parse("""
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
  Log.Information("[STRUCTURE] GENERIC TYPE — schema generated from StructuredResult");
  
  // The generic result type supplies the JSON schema and returns a typed Result.
  ChatResponse<StructuredResult> response = await chatClient.GetResponseAsync<StructuredResult>(
    [new(ChatRole.System, StructuredOutputPrompt), new(ChatRole.User, request.Message)],
    cancellationToken: cancellationToken);

  return TypedResults.Ok(response.Result);
})
  .WithName("GenericTypeOutput")
  .WithSummary("Generate structured output from a C# type")
  .Produces<StructuredResult>(StatusCodes.Status200OK);

app.MapPost("/json_schema", async Task<IResult> (
  ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  Log.Information("[STRUCTURE] JSON SCHEMA — explicit schema without a C# response type");
  // The non-generic call sends an explicit schema and reads the response as JSON, without a C# response type.
  
  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.System, StructuredOutputPrompt), new(ChatRole.User, request.Message)],
    new ChatOptions
    {
      ResponseFormat = ChatResponseFormat.ForJsonSchema(outputSchema, "structured_output"),
      AdditionalProperties = new() { ["strict"] = true } // Enforce OpenAI strict schema compliance
    },
    cancellationToken);

  // Schema compliance constrains shape, not the factual correctness of category or summary.
  return TypedResults.Ok(JsonElement.Parse(response.Text));
})
  .WithName("JsonSchemaOutput")
  .WithSummary("Generate structured output from an explicit JSON schema")
  .Produces<JsonElement>(StatusCodes.Status200OK);

app.Run();
