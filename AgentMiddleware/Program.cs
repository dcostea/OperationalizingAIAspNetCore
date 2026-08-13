using AgentMiddleware;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;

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

builder.Services.AddSingleton<AIAgent>(services =>
{
  ChatClientAgent agent = services.GetRequiredService<IChatClient>()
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
  AgentSession session = await agent.CreateSessionAsync(cancellationToken);
  session.StateBag.SetValue("operator", request.Operator);
  session.StateBag.SetValue("mission", request.Mission);

  try
  {
    AgentResponse response = await agent.RunAsync(
      request.Message,
      session,
      cancellationToken: cancellationToken);

    return Results.Ok(new { answer = response.Text });
  }
  catch (UnauthorizedAccessException exception)
  {
    return Results.Problem(
      title: "Agent request forbidden",
      detail: exception.Message,
      statusCode: StatusCodes.Status403Forbidden);
  }
})
  .WithName("RunAgent")
  .WithSummary("Run all three Agent Framework middleware types with session-aware state.");

Log.Information("[CHAT CLIENT: OpenAI]");

app.Run();
