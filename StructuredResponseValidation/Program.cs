using System.ComponentModel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;
using StructuredResponseValidation;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

// The interactive sample uses a real OpenAI client. Deterministic tests can replace
// IChatClient with scripted malformed or semantically invalid responses.
builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  string model = configuration["OpenAI:ModelId"]
    ?? throw new InvalidOperationException("OpenAI:ModelId configuration is missing.");
  string apiKey = configuration["OpenAI:ApiKey"]
    ?? throw new InvalidOperationException("OpenAI:ApiKey configuration is missing.");

  return new OpenAIClient(apiKey)
    .GetChatClient(model)
    .AsIChatClient();
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();
int httpRequestCount = 0;

// Asks the model for a typed TriageResult (schema enforced by GetResponseAsync<T>),
// then applies application-level validation the schema cannot express: confidence range,
// category whitelist, and summary that must not simply echo the input back.
app.MapPost("/triage", async (
  [FromBody] ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  int httpRequestId = Interlocked.Increment(ref httpRequestCount);
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST #{HttpRequestId}] [TRIAGE] {PromptCharacters} chars", httpRequestId, request.Message.Length);

  ChatResponse<TriageResult> response = await chatClient.GetResponseAsync<TriageResult>(
    [
      new(ChatRole.System,
        """
        You are a support ticket triage assistant.
        Classify the user's message into a category, assign a confidence between 0 and 1,
        and write a one-sentence summary in your own words.
        """),
      new(ChatRole.User, request.Message)
    ],
    cancellationToken: cancellationToken);

  // Structured output guarantees the SHAPE, not the CONTENT. TryGetResult catches
  // malformed JSON; the checks below catch semantically invalid but well-formed answers.
  if (!response.TryGetResult(out TriageResult? result))
  {
    Log.Warning("[HTTP RESPONSE #{HttpRequestId}] [502] Structured output parse failed", httpRequestId);
    return Results.Problem(
      title: "Invalid model output",
      detail: "The model returned an unusable response.",
      statusCode: StatusCodes.Status502BadGateway);
  }

  List<string> violations = TriageResultValidator.Validate(result, request.Message);
  if (violations.Count > 0)
  {
    Log.Warning("[HTTP RESPONSE #{HttpRequestId}] [502] Structured output failed validation: {ViolationCodes}",
      httpRequestId, string.Join("; ", violations));
    return Results.Problem(
      title: "Model output failed validation",
      detail: "The model returned a response that did not satisfy application policy.",
      statusCode: StatusCodes.Status502BadGateway);
  }

  Log.Information("[HTTP RESPONSE #{HttpRequestId}] [200 OK] Category: {Category}, Confidence: {Confidence:F2}",
    httpRequestId, result.Category, result.Confidence);
  return Results.Ok(result);
})
  .WithName("Triage")
  .WithSummary("Classify a support message into a validated, typed triage result.");

app.Run();

public partial class Program;

namespace StructuredResponseValidation
{
  public sealed class TriageResult
  {
    [Description("One of: Billing, Technical, Account, Other")]
    public required string Category { get; set; }

    [Description("Confidence between 0.0 and 1.0")]
    public required double Confidence { get; set; }

    [Description("One-sentence summary of the user's issue, in the assistant's own words")]
    public required string Summary { get; set; }
  }

  public static class TriageResultValidator
  {
    private static readonly string[] AllowedCategories = ["Billing", "Technical", "Account", "Other"];

    public static List<string> Validate(TriageResult result, string originalMessage)
    {
      List<string> violations = [];

      if (string.IsNullOrWhiteSpace(result.Category))
      {
        violations.Add("category_required");
      }
      else if (!AllowedCategories.Contains(result.Category, StringComparer.OrdinalIgnoreCase))
      {
        violations.Add("category_not_allowed");
      }

      if (!double.IsFinite(result.Confidence))
      {
        violations.Add("confidence_not_finite");
      }
      else if (result.Confidence is < 0.0 or > 1.0)
      {
        violations.Add("confidence_out_of_range");
      }

      if (string.IsNullOrWhiteSpace(result.Summary))
      {
        violations.Add("summary_required");
      }
      else if (string.Equals(result.Summary.Trim(), originalMessage.Trim(), StringComparison.OrdinalIgnoreCase))
      {
        violations.Add("summary_echoes_input");
      }

      return violations;
    }
  }
}
