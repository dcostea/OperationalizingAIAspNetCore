using ChatContextReduction;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

builder.Services.AddSingleton<ConversationStore>();
builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  return configuration.GetSection("ChatContextOptions").Get<ChatContextOptions>() ?? new ChatContextOptions();
});

builder.Services.AddSingleton<IChatClient>(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  string model = configuration["OpenAI:ModelId"]
    ?? throw new InvalidOperationException("OpenAI:ModelId configuration is missing.");
  string apiKey = configuration["OpenAI:ApiKey"]
    ?? throw new InvalidOperationException("OpenAI:ApiKey configuration is missing.");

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

app.MapPost("/chat/unreduced", async (
  [FromBody] ChatRequest request,
  ConversationStore conversationStore,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
    await SendAsync(
      ChatMode.Unreduced,
      request,
      conversationStore,
      chatClient,
      reducer: null,
      cancellationToken))
  .WithName("UnreducedChat")
  .WithSummary("Append every turn and send the complete conversation history.");

app.MapPost("/chat/trimmed", async (
  [FromBody] ChatRequest request,
  ConversationStore conversationStore,
  IChatClient chatClient,
  MessageCountingChatReducer reducer,
  CancellationToken cancellationToken) =>
    await SendAsync(
      ChatMode.Trimmed,
      request,
      conversationStore,
      chatClient,
      reducer,
      cancellationToken))
  .WithName("TrimmedChat")
  .WithSummary("Append every turn but send only the most recent messages.");

app.MapPost("/chat/summarized", async (
  [FromBody] ChatRequest request,
  ConversationStore conversationStore,
  IChatClient chatClient,
  SummarizingChatReducer reducer,
  CancellationToken cancellationToken) =>
    await SendAsync(
      ChatMode.Summarized,
      request,
      conversationStore,
      chatClient,
      reducer,
      cancellationToken))
  .WithName("SummarizedChat")
  .WithSummary("Append every turn but summarize older messages before the provider call.");

app.MapDelete("/chat/{mode}/{conversationId}", async (
  ChatMode mode,
  string conversationId,
  ConversationStore conversationStore,
  CancellationToken cancellationToken) =>
{
  string normalizedMode = mode.ToString().ToLowerInvariant();
  string storeKey = $"{normalizedMode}:{conversationId}";
  int removedMessageCount = await conversationStore.ClearAsync(storeKey, cancellationToken);
  return Results.Ok(new { conversationId, mode = normalizedMode, removedMessageCount });
})
  .WithName("ClearConversation")
  .WithSummary("Clear one mode's process-local conversation history.");

app.Run();

static async Task<IResult> SendAsync(
  ChatMode mode,
  ChatRequest request,
  ConversationStore conversationStore,
  IChatClient chatClient,
  IChatReducer? reducer,
  CancellationToken cancellationToken)
{
  string storeKey = $"{mode.ToString().ToLowerInvariant()}:{request.ConversationId}";

  return await conversationStore.UseConversationAsync(
    storeKey,
    async (history, token) =>
    {
      ChatMessage userMessage = new(ChatRole.User, request.Message);
      List<ChatMessage> pendingHistory = [.. history, userMessage];

      List<ChatMessage> messagesSent = reducer is null
        ? pendingHistory
        : [.. await reducer.ReduceAsync(pendingHistory, token)];

      ChatResponse response = await chatClient.GetResponseAsync(messagesSent, cancellationToken: token);
      history.Add(userMessage);
      history.AddRange(response.Messages);

      int estimatedStoredCharacters = history.Sum(message => message.Text?.Length ?? 0);
      int estimatedSentCharacters = messagesSent.Sum(message => message.Text?.Length ?? 0);

      Log.Information(
        "[CONTEXT {Mode}] [CONVERSATION {ConversationId}] Stored {StoredMessageCount} messages/{StoredCharacters} chars; sent {SentMessageCount} messages/{SentCharacters} chars",
        mode,
        request.ConversationId,
        history.Count,
        estimatedStoredCharacters,
        messagesSent.Count,
        estimatedSentCharacters);

      return Results.Ok(new
      {
        conversationId = request.ConversationId,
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
    },
    cancellationToken);
}

public partial class Program;
