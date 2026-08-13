using FakeChatClientTool;
using GuardrailedChatPipeline;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;
using System.Text.Json;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClientOptions section is missing.");

  return new FakeChatClient(options);
})
  .Use(GuardrailedOutputMiddleware.ApplyAsync, null)
  .Use(GuardrailedChatInputMiddleware.ApplyAsync, null)
  .Use(DeterministicSupportResponseMiddleware.ApplyAsync, null);
builder.Services.AddOpenApi();

WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/support-summary", async (
  [FromBody] GuardrailedChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  ChatResponse response = await chatClient.GetResponseAsync(
    [new ChatMessage(ChatRole.User, JsonSerializer.Serialize(request))],
    cancellationToken: cancellationToken);

  string outcome = response.AdditionalProperties?["guardrail.outcome"]?.ToString() ?? "unknown";
  if (string.Equals(outcome, "replaced", StringComparison.Ordinal))
  {
    Log.Warning("[GUARDRAIL] Output replaced. Violation: {ViolationCode}",
      response.AdditionalProperties?["guardrail.violation"]);
  }
  else
  {
    Log.Information("[GUARDRAIL] Output allowed. Category: {Category}",
      response.AdditionalProperties?["guardrail.category"]);
  }

  return Results.Ok(new { answer = response.Text, guardrail_outcome = outcome });
})
  .WithName("GuardrailedSupportSummary")
  .WithSummary("Send support content through a composed guardrail pipeline.");

Log.Information("[CHAT CLIENT: FakeChatClient]");

app.Run();

namespace GuardrailedChatPipeline
{
  public sealed record GuardrailedChatRequest(string Question, string RetrievedDocument, string Scenario = "normal");

  public partial class Program;
}
