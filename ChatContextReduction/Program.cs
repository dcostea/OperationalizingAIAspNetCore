using ChatContextReduction;
using ChatDomain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  return configuration.GetSection("ChatContextOptions").Get<ChatContextOptions>()!;
});

builder.Services.AddChatClient(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  string model = configuration["OpenAI:ModelId"]!;
  string apiKey = configuration["OpenAI:ApiKey"]!;

  return new OpenAIClient(apiKey)
    .GetChatClient(model)
    .AsIChatClient();
});

builder.Services.AddSingleton<MessageCountingChatReducer>(serviceProvider =>
{
  ChatContextOptions options = serviceProvider.GetRequiredService<ChatContextOptions>();
  return new MessageCountingChatReducer(options.RetainedMessageCount);
});

builder.Services.AddSingleton<SummarizingChatReducer>(serviceProvider =>
{
  IChatClient chatClient = serviceProvider.GetRequiredService<IChatClient>();
  ChatContextOptions options = serviceProvider.GetRequiredService<ChatContextOptions>();
  return new SummarizingChatReducer(
    chatClient,
    options.RetainedMessageCount,
    options.SummarizationThreshold);
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

// One shared history per mode; this demo uses a single sequential caller.
List<ChatMessage> unreducedHistory = [];
List<ChatMessage> trimmedHistory = [];
List<ChatMessage> summarizedHistory = [];

app.MapPost("/chat/unreduced", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
    await SendAsync(
      ChatMode.Unreduced,
      request,
      unreducedHistory,
      chatClient,
      reducer: null,
      cancellationToken))
  .WithName("UnreducedChat")
  .WithSummary("Append every turn and send the complete conversation history.")
  .WithDescription("Send sequential messages and inspect the complete history sent to the provider.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

app.MapPost("/chat/trimmed", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  MessageCountingChatReducer reducer,
  CancellationToken cancellationToken) =>
    await SendAsync(
      ChatMode.Trimmed,
      request,
      trimmedHistory,
      chatClient,
      reducer,
      cancellationToken))
  .WithName("TrimmedChat")
  .WithSummary("Append every turn but send only the most recent messages.")
  .WithDescription("Send the same messages and inspect how the reducer keeps only recent history.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

app.MapPost("/chat/summarized", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  SummarizingChatReducer reducer,
  CancellationToken cancellationToken) =>
    await SendAsync(
      ChatMode.Summarized,
      request,
      summarizedHistory,
      chatClient,
      reducer,
      cancellationToken))
  .WithName("SummarizedChat")
  .WithSummary("Append every turn but summarize older messages before the provider call.")
  .WithDescription("Send sequential messages and inspect how older history is summarized before the provider call.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

app.MapDelete("/chat/{mode}", (ChatMode mode) =>
{
  List<ChatMessage>? history = mode switch
  {
    ChatMode.Unreduced => unreducedHistory,
    ChatMode.Trimmed => trimmedHistory,
    ChatMode.Summarized => summarizedHistory,
    _ => null
  };

  if (history is null)
  {
    return Results.BadRequest("Use Unreduced, Trimmed, or Summarized.");
  }

  int removedMessageCount = history.Count;
  history.Clear();
  return Results.Ok(new { mode = mode.ToString().ToLowerInvariant(), removedMessageCount });
})
  .WithName("ClearConversation")
  .WithSummary("Clear one mode's process-local conversation history.")
  .WithDescription("Clear the selected mode's in-memory history.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

Log.Information("[CHAT CLIENT: OpenAI]");

app.Run();

static async Task<IResult> SendAsync(
  ChatMode mode,
  ChatRequest request,
  List<ChatMessage> history,
  IChatClient chatClient,
  IChatReducer? reducer,
  CancellationToken cancellationToken)
{
  ChatMessage userMessage = new(ChatRole.User, request.Message);
  List<ChatMessage> pendingHistory = [.. history, userMessage];

  if (mode == ChatMode.Summarized)
  {
    Log.Information(
      "[CONTEXT SUMMARIZATION] Checking {MessageCount} messages; reduction may make an additional model call before the answer call",
      pendingHistory.Count);
  }

  List<ChatMessage> messagesSent = reducer is null
    ? pendingHistory
    : [.. await reducer.ReduceAsync(pendingHistory, cancellationToken)];

  ChatResponse response = await chatClient.GetResponseAsync(messagesSent, cancellationToken: cancellationToken);
  history.Add(userMessage);
  history.AddRange(response.Messages);

  int estimatedStoredCharacters = history.Sum(message => message.Text?.Length ?? 0);
  int estimatedSentCharacters = messagesSent.Sum(message => message.Text?.Length ?? 0);

  Log.Information(
    "[CONTEXT {Mode}] Stored {StoredMessageCount} messages/{StoredCharacters} chars; sent {SentMessageCount} messages/{SentCharacters} chars",
    mode,
    history.Count,
    estimatedStoredCharacters,
    messagesSent.Count,
    estimatedSentCharacters);

  return Results.Ok(new
  {
    mode = mode.ToString().ToLowerInvariant(),
    answer = response.Text,
    storedMessageCount = history.Count,
    sentMessageCount = messagesSent.Count,
    estimatedStoredCharacters,
    estimatedSentCharacters,
    sentMessages = messagesSent.Select(message => new
    {
      role = message.Role.ToString().ToLowerInvariant(),
      text = message.Text
    })
  });
}
