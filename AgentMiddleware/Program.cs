using AgentMiddleware;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));
builder.Services.AddSingleton<AIAgent>(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  string model = configuration["OpenAI:ModelId"]
    ?? throw new InvalidOperationException("OpenAI:ModelId configuration is missing.");
  string apiKey = configuration["OpenAI:ApiKey"]
    ?? throw new InvalidOperationException("OpenAI:ApiKey configuration is missing.");

  ChatClientAgent agent = new OpenAIClient(apiKey)
    .GetChatClient(model)
    .AsIChatClient()
    .AsAIAgent(new ChatClientAgentOptions
    {
      Name = "MovementAgent",
      Description = "Executes safe robot movement commands.",
      ChatOptions = new ChatOptions
      {
        Instructions = "Use the movement tools to execute the request, then summarize the result.",
        Tools =
        [
          AIFunctionFactory.Create(MovementTools.MoveForward),
          AIFunctionFactory.Create(MovementTools.MoveBackward),
          AIFunctionFactory.Create(MovementTools.Stop)
        ]
      }
    });

  return agent
    .AsBuilder()
    .Use(sharedFunc: AgentSharedFunctionMiddleware.AuthorizeAndEnrichAsync)
    .Use(runFunc: AgentResponseMiddleware.AddAuditEnvelopeAsync, runStreamingFunc: null)
    .Use(AgentFunctionCallingMiddleware.ConstrainBackwardDistanceAsync)
    .Use(AgentFunctionCallingMiddleware.AuditAsync)
    .Build();
});
builder.Services.AddOpenApi();

WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/agent", async (
  AgentRequest request,
  AIAgent agent,
  CancellationToken cancellationToken) =>
{
  // Teaching-only simulated policy input. Production authorization must come from
  // authenticated claims, not a caller-controlled request field.
  AgentSession session = await agent.CreateSessionAsync(cancellationToken);
  session.StateBag.SetValue("operator", request.Operator);
  session.StateBag.SetValue("mission", request.Mission);

  AgentResponse response = await agent.RunAsync(
    request.Message,
    session,
    cancellationToken: cancellationToken);

  return Results.Ok(new { answer = response.Text });
})
  .WithName("RunAgent")
  .WithSummary("Run all three Agent Framework middleware types with session-aware state.");

app.Run();

namespace AgentMiddleware
{
  public sealed record AgentRequest(string Message, string Operator, string Mission);

  public partial class Program;
}
