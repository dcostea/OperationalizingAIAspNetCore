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

#pragma warning disable MEAI001 // Built-in chat reducers are experimental.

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

// Full histories stay local; reducers change only the input sent to the model.
// All callers share these lists. Use one sequential caller for the demo.
List<ChatMessage> unreducedHistory = [];
List<ChatMessage> trimmedHistory = [];
List<ChatMessage> summarizedHistory = [];
int requestCount = 0;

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
      Interlocked.Increment(ref requestCount),
      cancellationToken))
  .WithName("UnreducedChat")
  .WithDescription("Send the latest message with full history. Inspect sentMessages; storedMessageCount includes the new answer. Use one sequential caller.")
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
      Interlocked.Increment(ref requestCount),
      cancellationToken))
  .WithName("TrimmedChat")
  .WithDescription("Send the latest message with recent history. Inspect sentMessages; full history stays stored. Trimming needs no extra model call.")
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
      Interlocked.Increment(ref requestCount),
      cancellationToken))
  .WithName("SummarizedChat")
  .WithDescription("Summarize older history when the threshold is exceeded, using an extra model call before the answer. Inspect sentMessages; full history stays stored.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

Log.Information("[CHAT CLIENT] OpenAI: real answer and summary calls");

app.Run();

static async Task<IResult> SendAsync(
  ChatMode mode,
  ChatRequest request,
  List<ChatMessage> history,
  IChatClient chatClient,
  IChatReducer? reducer,
  int requestId,
  CancellationToken cancellationToken)
{
  Log.Information(
    "[HTTP REQUEST #{RequestId}] {Mode}",
    requestId,
    mode.ToString().ToUpperInvariant());

  ChatMessage userMessage = new(ChatRole.User, request.Message);
  List<ChatMessage> pendingHistory = [.. history, userMessage];

  if (mode == ChatMode.Summarized)
  {
    Log.Information(
      "[SUMMARIZE #{RequestId}] May call model before answer",
      requestId);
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
    "[HTTP RESPONSE #{RequestId}] {Mode}: storedMessages={StoredMessageCount}; storedChars={StoredCharacters}; sentMessages={SentMessageCount}; sentChars={SentCharacters}",
    requestId,
    mode.ToString().ToUpperInvariant(),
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
