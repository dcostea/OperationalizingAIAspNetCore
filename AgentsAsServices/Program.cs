using AITools;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.DevUI;
using Microsoft.Agents.AI.Hosting;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

string model = builder.Configuration["OpenAI:ModelId"]!;
string apiKey = builder.Configuration["OpenAI:ApiKey"]!;

IChatClient chatClient = new OpenAIClient(apiKey)
  .GetChatClient(model)
  .AsIChatClient();

AIAgent environmentAgent = chatClient.AsAIAgent("""
  ## PERSONA
  You are the Environment Agent
  Before any exploration steps, you must read sensors for temperature, humidity, rain drops, and wind speed.

  ## ACTIONS
  1. Read sensors for temperature, humidity, rain drops, wind speed (use SensorsPlugin tools)
  2. Provide clear environmental report for other agents to use

  ## OUTPUT TEMPLATE
  Respond only with the environmental report, without any additional explanations.
  """,
  "EnvironmentAgent",
  tools: [.. SensorTools.AsAITools()]);

AIAgent safetyAgent = chatClient.AsAIAgent("""
  ## PERSONA
  You are the Safety Agent

  ## ACTIONS
  1. Analyze the environmental report for any danger (fire or rain)
  2. Activate safety measures if fire or rain danger detected (using FireDetectorPlugin and RainDetectorPlugin tools)
  3. ALWAYS Provide safety clearance based on the analysis of environmental report

  ## CONSTRAINTS
  ALWAYS expect environmental report before proceeding with safety clearance.
  """,
  "SafetyAgent",
  tools: [.. FireDetectorTools.AsAITools(), .. RainDetectorTools.AsAITools()]);

AIAgent motorsAgent = chatClient.AsAIAgent("""
  ## PERSONA
  You are the Motors Agent

  ## ACTIONS
  1. If safety clearance is denied (not granted), STOP immediately
  2. If safety clearance is granted, proceed with the route from the original MISSION COMMAND
  3. Break down the route into basic movements such as forward, backward, turn left, turn right, or stop
  4. Execute basic movements using the corresponding motor functions (using MotorsPlugin tools)

  ## OUTPUT TEMPLATE
  Respond only with the movements, without any additional explanations.
  """,
  "MotorsAgent",
  tools: [.. MotorTools.AsAITools()]);

builder.AddAIAgent("EnvironmentAgent", (_, _) => environmentAgent);
builder.AddAIAgent("SafetyAgent", (_, _) => safetyAgent);
builder.AddAIAgent("MotorsAgent", (_, _) => motorsAgent);

builder.AddWorkflow("RobotCarWorkflow", (sp, name) =>
{
  AIAgent environment = sp.GetRequiredKeyedService<AIAgent>("EnvironmentAgent");
  AIAgent safety = sp.GetRequiredKeyedService<AIAgent>("SafetyAgent");
  AIAgent motors = sp.GetRequiredKeyedService<AIAgent>("MotorsAgent");
  return AgentWorkflowBuilder.BuildSequential(name, [environment, safety, motors]);
}).AddAsAIAgent();

builder.Services.AddOpenApi();
builder.AddDevUI();
builder.AddOpenAIResponses();
builder.AddOpenAIConversations();

WebApplication app = builder.Build();
app.UseHttpsRedirection();

app.MapOpenApi();
app.MapScalarApiReference();
app.MapDevUI();
app.MapOpenAIResponses();
app.MapOpenAIConversations();

app.MapGet("/chat", async (
  string message,
  [FromKeyedServices("MotorsAgent")] AIAgent agent) =>
  await agent.RunAsync(message));

app.MapGet("/workflow", async (
  string missionCommand,
  [FromKeyedServices("RobotCarWorkflow")] AIAgent workflow) =>
  await workflow.RunAsync(missionCommand));

app.Run();
