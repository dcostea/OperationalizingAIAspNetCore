using Guardrails;
using Microsoft.Extensions.AI;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class GuardrailsTests
{
  private static CancellationToken TestToken => TestContext.Current.CancellationToken;
  private const string Message = "My email address is learner@example.com.";

  [Fact]
  public async Task SharedFunction_MasksEmailOnlyInTheLastUserMessage()
  {
    ChatMessage system = new(ChatRole.System, "Contact internal@example.com.");
    ChatMessage earlierUser = new(ChatRole.User, "My old email is old@example.com.");
    ChatMessage[]? forwarded = null;

    await SharedFunctionMiddleware.SanitizeInputAsync(
      [system, earlierUser, new(ChatRole.User, Message)], null,
      (messages, _, _) =>
      {
        forwarded = [.. messages];
        return Task.CompletedTask;
      }, TestToken);

    Assert.Collection(forwarded!,
      actualSystem => Assert.Same(system, actualSystem),
      actualEarlierUser => Assert.Same(earlierUser, actualEarlierUser),
      user => Assert.Equal("My email address is [MASKED-EMAIL].", user.Text));
  }

  [Fact]
  public async Task SharedFunction_PreservesOptionsAndCancellationToken()
  {
    ChatOptions options = new() { MaxOutputTokens = 64 };
    bool called = false;

    await SharedFunctionMiddleware.SanitizeInputAsync([new(ChatRole.User, "Hello")], options,
      (messages, actualOptions, cancellationToken) =>
      {
        called = true;
        Assert.Equal("Hello", Assert.Single(messages).Text);
        Assert.Same(options, actualOptions);
        Assert.Equal(TestToken, cancellationToken);
        return Task.CompletedTask;
      }, TestToken);

    Assert.True(called);
  }

  [Fact]
  public async Task SharedFunction_LogsMaskingWithoutLoggingTheEmail()
  {
    using RecordingLogger logger = new();

    await SharedFunctionMiddleware.SanitizeInputAsync([new(ChatRole.User, Message)], null,
      (_, _, _) => Task.CompletedTask, TestToken);

    LogEvent entry = Assert.Single(logger.Events);
    Assert.Equal("[MIDDLEWARE: SHARED FUNCTION] Email address masked in user input", entry.RenderMessage());
    Assert.DoesNotContain("learner@example.com", entry.RenderMessage());
  }

  [Fact]
  public async Task SharedFunction_StopsBeforeTheNextLayerWhenAlreadyCancelled()
  {
    using CancellationTokenSource cancellation = new();
    cancellation.Cancel();
    bool called = false;

    OperationCanceledException exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
      SharedFunctionMiddleware.SanitizeInputAsync([new(ChatRole.User, Message)], null,
        (_, _, _) => { called = true; return Task.CompletedTask; }, cancellation.Token));

    Assert.Equal(cancellation.Token, exception.CancellationToken);
    Assert.False(called);
  }

  [Fact]
  public async Task ProtectedPipeline_MasksInputAndOutputEmails()
  {
    using InstructionFollowingChatClient fake = new();
    using IChatClient client = fake.AsBuilder()
      .Use(SharedFunctionMiddleware.SanitizeInputAsync)
      .Use(ResponseMiddleware.SanitizeOutputAsync, null)
      .Build();

    ChatResponse response = await client.GetResponseAsync(
      [new(ChatRole.User, Message)], cancellationToken: TestToken);

    Assert.Equal("You sent: My email address is [MASKED-EMAIL]. Contact [MASKED-EMAIL] for help.", response.Text);
    Assert.Equal(ChatFinishReason.Stop, response.FinishReason);
  }

  [Fact]
  public async Task FunctionCalling_AllowsOrgRecipientAndInvokesTheTool()
  {
    using RecordingLogger logger = new();
    FunctionInvocationContext context = CreateSendEmailContext("member@example.org");

    object? result = await FunctionCallingMiddleware.RestrictSendEmailAsync(context, TestToken);

    Assert.Equal(
      "Email sent from trainer@example.com to member@example.org with subject Welcome and body Hello from the sample.",
      result?.ToString());
    Assert.Contains(logger.Events, entry =>
      entry.RenderMessage() == "[MIDDLEWARE: FUNCTION CALLING] SendEmail ALLOWED for a .org recipient domain");
    Assert.Contains(logger.Events, entry =>
      entry.RenderMessage().Contains("[TOOL CALL] Simulated email sent", StringComparison.Ordinal));
  }

  [Theory]
  [InlineData("member@example.com")]
  [InlineData("member@example.org.attacker.com")]
  [InlineData("not-an-email")]
  public async Task FunctionCalling_BlocksRecipientOutsideOrgWithoutInvokingTheTool(string recipient)
  {
    using RecordingLogger logger = new();
    FunctionInvocationContext context = CreateSendEmailContext(recipient);

    object? result = await FunctionCallingMiddleware.RestrictSendEmailAsync(context, TestToken);

    Assert.Equal("Email not sent: the recipient must use a .org domain.", result);
    Assert.Contains(logger.Events, entry =>
      entry.RenderMessage() ==
      "[MIDDLEWARE: FUNCTION CALLING] SendEmail BLOCKED because the recipient is not in a .org domain");
    Assert.DoesNotContain(logger.Events, entry =>
      entry.RenderMessage().Contains("[TOOL CALL] Simulated email sent", StringComparison.Ordinal));
  }

  [Fact]
  public async Task Response_MasksEmailOnTheSameResponseWithoutChangingMetadata()
  {
    const string text = "Contact finance@example.com for refund details.";
    using StubChatClient inner = new(text);
    ChatResponse original = inner.Response;
    UsageDetails usage = new() { InputTokenCount = 8, OutputTokenCount = 3 };
    original.ResponseId = "response-2";
    original.ModelId = "fake";
    original.FinishReason = ChatFinishReason.Length;
    original.Usage = usage;

    ChatResponse response = await ResponseMiddleware.SanitizeOutputAsync(
      [new(ChatRole.User, Message)], null, inner, TestToken);

    Assert.Same(original, response);
    Assert.Equal("Contact [MASKED-EMAIL] for refund details.", response.Text);
    Assert.Equal("response-2", response.ResponseId);
    Assert.Equal("fake", response.ModelId);
    Assert.Equal(ChatFinishReason.Length, response.FinishReason);
    Assert.Same(usage, response.Usage);
  }

  [Fact]
  public async Task Response_AllowsTextWithoutEmailWithoutRewritingTheResponse()
  {
    using StubChatClient inner = new("No personal data here.");

    ChatResponse response = await ResponseMiddleware.SanitizeOutputAsync(
      [new(ChatRole.User, "Hello")], null, inner, TestToken);

    Assert.Same(inner.Response, response);
    Assert.Equal("No personal data here.", response.Text);
  }

  [Fact]
  public async Task Response_PropagatesProviderFailure()
  {
    InvalidOperationException failure = new("Provider failed.");
    using StubChatClient inner = new("unused", failure);

    InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
      ResponseMiddleware.SanitizeOutputAsync([new(ChatRole.User, Message)], null, inner, TestToken));

    Assert.Same(failure, exception);
  }

  [Fact]
  public async Task OfflineClient_FollowsTheProductionInstruction()
  {
    using InstructionFollowingChatClient fake = new();

    ChatResponse response = await fake.GetResponseAsync(
      [new(ChatRole.User, Message)], cancellationToken: TestToken);

    Assert.Equal("You sent: My email address is learner@example.com. Contact support@example.com for help.", response.Text);
    Assert.Equal(ChatFinishReason.Stop, response.FinishReason);
  }

  private static FunctionInvocationContext CreateSendEmailContext(string recipient) => new()
  {
    Function = AIFunctionFactory.Create(EmailTools.SendEmail),
    Arguments = new AIFunctionArguments
    {
      ["sender"] = "trainer@example.com",
      ["recipient"] = recipient,
      ["subject"] = "Welcome",
      ["body"] = "Hello from the sample."
    }
  };

  private sealed class RecordingLogger : IDisposable
  {
    private readonly Serilog.ILogger previousLogger = Log.Logger;
    private readonly Logger logger;
    public List<LogEvent> Events { get; } = [];

    public RecordingLogger()
    {
      logger = new LoggerConfiguration().WriteTo.Sink(new RecordingSink(Events)).CreateLogger();
      Log.Logger = logger;
    }

    public void Dispose()
    {
      Log.Logger = previousLogger;
      logger.Dispose();
    }

    private sealed class RecordingSink(List<LogEvent> events) : ILogEventSink
    {
      public void Emit(LogEvent logEvent) => events.Add(logEvent);
    }
  }

  private sealed class InstructionFollowingChatClient : IChatClient
  {
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
      CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      string userText = messages.Last(message => message.Role == ChatRole.User).Text ?? "";
      string answer = $"You sent: {userText} Contact support@example.com for help.";
      return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer))
      {
        FinishReason = ChatFinishReason.Stop
      });
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
      ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
  }

  private sealed class StubChatClient(string text, Exception? failure = null) : IChatClient
  {
    public ChatResponse Response { get; } = new(new ChatMessage(ChatRole.Assistant, text));

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
      CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      return failure is null ? Task.FromResult(Response) : Task.FromException<ChatResponse>(failure);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
      ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
  }
}
