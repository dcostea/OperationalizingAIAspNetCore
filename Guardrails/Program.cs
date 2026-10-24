using Guardrails;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

// OpenAIClient
builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  var client = new OpenAIClient(configuration["OpenAI:ApiKey"])
    .GetChatClient(configuration["OpenAI:ModelId"])
    .AsIChatClient();

  return client;
});

builder.Services.AddOpenApi();

WebApplication app = builder.Build();
app.MapOpenApi();
app.MapScalarApiReference();

// Configure the chat options to use the SendEmail tool and disable reasoning effort
ChatOptions chatOptions = new()
{
  Tools = [AIFunctionFactory.Create(EmailTools.SendEmail)],
  Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None }
};

app.MapPost("/chat", async Task<IResult> (
  ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken,
  bool sharedFunction = false,
  bool responseMiddleware = false,
  bool functionCallingMiddleware = false) =>
{
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST] POST /chat (SharedFunction: {sharedFunction} Response: {responseMiddleware} FunctionCalling: {functionCallingMiddleware})",
    sharedFunction, responseMiddleware, functionCallingMiddleware);

  ChatClientBuilder clientBuilder = chatClient.AsBuilder();

  // Add SharedFunction middleware
  if (sharedFunction)
  {
    clientBuilder.Use(SharedFunctionMiddleware.SanitizeInputAsync);
  }

  // Add Response middleware
  if (responseMiddleware)
  {
    clientBuilder.Use(ResponseMiddleware.SanitizeOutputAsync, null);
  }

  // Add FunctionCalling middleware
  if (functionCallingMiddleware)
  {
    clientBuilder.UseFunctionInvocation(configure: options =>
      options.FunctionInvoker = FunctionCallingMiddleware.RestrictSendEmailAsync);
  }
  else
  {
    clientBuilder.UseFunctionInvocation();
  }

  string Instructions = """
    If the user asks to send an email, call SendEmail once with the sender, recipient, subject, and body,
    then report its result.
    Otherwise, repeat the user's message.
    """;

  ChatResponse response = await clientBuilder.Build().GetResponseAsync(
    [new(ChatRole.System, Instructions), new(ChatRole.User, request.Message)],
    chatOptions,
    cancellationToken: cancellationToken);

  Log.Information("[HTTP RESPONSE] POST /chat — 200 OK");

  return TypedResults.Ok(new { answer = response.Text });
})
  .WithName("Chat client with middleware")
  .WithSummary("Toggle input and output masking, and SendEmail authorization independently")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

app.Run();
