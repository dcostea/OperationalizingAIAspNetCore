using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;
using Serilog.Events;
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
app.Use(async (httpContext, next) =>
{
  bool isStructuredOutputRequest =
    httpContext.Request.Path.StartsWithSegments("/generic_type") ||
    httpContext.Request.Path.StartsWithSegments("/json_schema");

  if (isStructuredOutputRequest)
  {
    Log.Information("[HTTP REQUEST] Caller -> API: {RequestMethod} {RequestPath}",
      httpContext.Request.Method,
      httpContext.Request.Path);
  }

  try
  {
    await next(httpContext);
  }
  finally
  {
    if (isStructuredOutputRequest)
    {
      Console.WriteLine("---");
    }
  }
});
app.UseSerilogRequestLogging(options =>
{
  options.MessageTemplate =
    "[HTTP RESPONSE] {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0} ms";
  options.GetLevel = (httpContext, _, _) =>
    httpContext.Request.Path.StartsWithSegments("/generic_type") ||
    httpContext.Request.Path.StartsWithSegments("/json_schema")
      ? LogEventLevel.Information
      : LogEventLevel.Verbose;
});

// Give both approaches the same JSON template; response-format metadata provides the actual shape constraint.
const string StructuredOutputPrompt = """
  Classify the support ticket and write a short summary.
  Return only JSON using this template, replacing the placeholders:
  {
    "category": "<Billing, Technical, Account, or Other>",
    "summary": "<one-sentence summary of the issue>"
  }
  Choose exactly one of the listed categories. Do not include Markdown or extra commentary.
  """;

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
  if (string.IsNullOrWhiteSpace(request.Message))
  {
    return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
      title: "Invalid request", detail: "Supply a nonblank support ticket.");
  }

  Log.Information("[STRUCTURE] GENERIC TYPE — schema generated from StructuredResult");
  // The generic result type supplies the JSON schema and returns a typed Result.
  ChatResponse<StructuredResult> response = await chatClient.GetResponseAsync<StructuredResult>(
    [new(ChatRole.System, StructuredOutputPrompt), new(ChatRole.User, request.Message)],
    cancellationToken: cancellationToken);

  return TypedResults.Ok(response.Result);
})
  .WithName("GenericTypeOutput")
  .WithSummary("Generate structured output from a C# type")
  .Produces<StructuredResult>(StatusCodes.Status200OK)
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
  // The non-generic call sends an explicit schema and reads the response as JSON, without a C# response type.
  ChatResponse response = await chatClient.GetResponseAsync(
    [new(ChatRole.System, StructuredOutputPrompt), new(ChatRole.User, request.Message)],
    new ChatOptions
    {
      ResponseFormat = ChatResponseFormat.ForJsonSchema(outputSchema, "structured_output"),
      AdditionalProperties = new() { ["strict"] = true }
    },
    cancellationToken);

  // Schema compliance constrains shape, not the factual correctness of category or summary.
  return TypedResults.Ok(JsonElement.Parse(response.Text));
})
  .WithName("JsonSchemaOutput")
  .WithSummary("Generate structured output from an explicit JSON schema")
  .Produces<JsonElement>(StatusCodes.Status200OK)
  .ProducesProblem(StatusCodes.Status400BadRequest);

app.Run();

namespace StructuredOutput
{
  public partial class Program;
}
