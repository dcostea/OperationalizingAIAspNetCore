using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using OpenAI;
using Serilog;
using StructuredResponseValidation;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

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

WebApplication app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapPost("/triage", async (
  [FromBody] ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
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

  if (!response.TryGetResult(out TriageResult? result))
  {
    return Results.Problem(
      title: "Invalid model output",
      detail: "The model returned an unusable response.",
      statusCode: StatusCodes.Status502BadGateway);
  }

  List<string> violations = TriageResultValidator.Validate(result, request.Message);
  if (violations.Count > 0)
  {
    Log.Warning("[VALIDATION] Model output failed: {ViolationCodes}", string.Join("; ", violations));
    return Results.Problem(
      title: "Model output failed validation",
      detail: "The model returned a response that did not satisfy application policy.",
      statusCode: StatusCodes.Status502BadGateway);
  }

  return Results.Ok(result);
})
  .WithName("Triage")
  .WithSummary("Classify a support message into a validated, typed triage result.");

Log.Information("[CHAT CLIENT: OpenAI]");

app.Run();
