using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class ContextReductionEndpointTests
{
  [Fact]
  public async Task Unreduced_SixTurnsSendsElevenMessagesAndStoresTwelve()
  {
    TrackingChatClient provider = new();
    await using ContextFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();
    JsonElement result = default;

    for (int turn = 1; turn <= 6; turn++)
    {
      result = await SendAsync(client, "unreduced", $"turn-{turn}");
      Assert.Equal(turn, provider.GenerationCallCount);
      Assert.Equal(turn * 2 - 1, provider.Calls[^1].Length);
      Assert.Equal(turn * 2, result.GetProperty("storedMessageCount").GetInt32());
      AssertSentMessages(result, provider.Calls[^1]);
    }

    Assert.Equal(11, result.GetProperty("sentMessageCount").GetInt32());
    Assert.Equal(12, result.GetProperty("storedMessageCount").GetInt32());
    Assert.Equal("turn-1", provider.Calls[^1][0].Text);
    Assert.Equal("turn-6", provider.Calls[^1][^1].Text);
    Assert.Equal(ChatRole.User, provider.Calls[^1][^1].Role);
    Assert.Single(provider.Calls[0]);
  }

  [Fact]
  public async Task Trimmed_SixTurnsSendsSixRecentMessagesButStoresTwelve()
  {
    TrackingChatClient provider = new();
    await using ContextFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();
    JsonElement result = default;

    for (int turn = 1; turn <= 6; turn++)
    {
      result = await SendAsync(client, "trimmed", $"turn-{turn}");
      Assert.Equal(turn, provider.GenerationCallCount);
      Assert.Equal(turn * 2, result.GetProperty("storedMessageCount").GetInt32());
      AssertSentMessages(result, provider.Calls[^1]);
    }

    MessageSnapshot[] sent = provider.Calls[^1];
    Assert.Equal(6, sent.Length);
    Assert.Equal(6, result.GetProperty("sentMessageCount").GetInt32());
    Assert.Equal(12, result.GetProperty("storedMessageCount").GetInt32());
    Assert.DoesNotContain(sent, message => message.Text.Contains("turn-1", StringComparison.Ordinal));
    Assert.Contains(sent, message => message.Role == ChatRole.User && message.Text == "turn-5");
    Assert.Equal(new MessageSnapshot(ChatRole.User, "turn-6"), sent[^1]);
  }

  [Fact]
  public async Task Summarized_SixthTurnCallsRealReducerThenSendsSummaryAndRecentTurns()
  {
    TrackingChatClient provider = new(summaryCallNumber: 6);
    await using ContextFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();

    for (int turn = 1; turn <= 5; turn++)
    {
      JsonElement result = await SendAsync(client, "summarized", $"turn-{turn}");
      Assert.Equal(turn, provider.GenerationCallCount);
      Assert.Equal(turn * 2 - 1, provider.Calls[^1].Length);
      AssertSentMessages(result, provider.Calls[^1]);
    }

    JsonElement final = await SendAsync(client, "summarized", "turn-6");

    Assert.Equal(7, provider.GenerationCallCount);
    MessageSnapshot[] summaryInput = provider.Calls[5];
    Assert.Contains(summaryInput, message => message.Text.Contains("turn-1", StringComparison.Ordinal));
    Assert.Contains(summaryInput, message => message.Role == ChatRole.System);
    MessageSnapshot[] answerInput = provider.Calls[6];
    Assert.Contains(answerInput, message => message.Text.Contains("summary marker", StringComparison.Ordinal));
    Assert.DoesNotContain(answerInput, message => message.Text.Contains("turn-1", StringComparison.Ordinal));
    Assert.Contains(answerInput, message => message.Role == ChatRole.User && message.Text == "turn-5");
    Assert.Equal(new MessageSnapshot(ChatRole.User, "turn-6"), answerInput[^1]);
    Assert.True(answerInput.Length < 11);
    Assert.Equal(12, final.GetProperty("storedMessageCount").GetInt32());
    AssertSentMessages(final, answerInput);
  }

  [Theory]
  [InlineData("Unreduced")]
  [InlineData("Trimmed")]
  [InlineData("Summarized")]
  public async Task Reset_ClearsOnlySelectedModeAndNextRequestSendsOneMessage(string selectedMode)
  {
    string modeName = selectedMode.ToLowerInvariant();
    TrackingChatClient provider = new();
    await using ContextFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();
    string[] modes = ["unreduced", "trimmed", "summarized"];
    foreach (string mode in modes)
    {
      JsonElement seeded = await SendAsync(client, mode, $"{mode} history");
      Assert.Equal(1, seeded.GetProperty("sentMessageCount").GetInt32());
      Assert.Equal(2, seeded.GetProperty("storedMessageCount").GetInt32());
    }

    using HttpResponseMessage response = await client.DeleteAsync($"/chat/{selectedMode}");
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    JsonElement reset = await response.Content.ReadFromJsonAsync<JsonElement>();
    Assert.Equal(2, reset.EnumerateObject().Count());
    Assert.Equal(modeName, reset.GetProperty("mode").GetString());
    Assert.Equal(2, reset.GetProperty("removedMessageCount").GetInt32());

    using HttpResponseMessage emptyReset = await client.DeleteAsync($"/chat/{selectedMode}");
    Assert.Equal(HttpStatusCode.OK, emptyReset.StatusCode);
    JsonElement empty = await emptyReset.Content.ReadFromJsonAsync<JsonElement>();
    Assert.Equal(0, empty.GetProperty("removedMessageCount").GetInt32());
    Assert.Equal(3, provider.GenerationCallCount);

    JsonElement fresh = await SendAsync(client, modeName, "fresh turn");
    Assert.Equal(new MessageSnapshot(ChatRole.User, "fresh turn"), Assert.Single(provider.Calls[^1]));
    Assert.Equal(1, fresh.GetProperty("sentMessageCount").GetInt32());
    Assert.Equal(2, fresh.GetProperty("storedMessageCount").GetInt32());
    AssertSentMessages(fresh, provider.Calls[^1]);

    foreach (string mode in modes.Where(mode => mode != modeName))
    {
      JsonElement retained = await SendAsync(client, mode, "next turn");
      Assert.Equal(3, provider.Calls[^1].Length);
      Assert.Equal($"{mode} history", provider.Calls[^1][0].Text);
      Assert.Equal(4, retained.GetProperty("storedMessageCount").GetInt32());
      AssertSentMessages(retained, provider.Calls[^1]);
    }

    Assert.Equal(6, provider.GenerationCallCount);
  }

  [Fact]
  public async Task Unreduced_FailedProviderCallDoesNotCommitPendingTurn()
  {
    TrackingChatClient provider = new(failCallNumber: 2);
    await using ContextFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();
    await SendAsync(client, "unreduced", "committed turn");

    InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
    {
      using HttpResponseMessage response = await client.PostAsJsonAsync(
        "/chat/unreduced", new ChatDomain.ChatRequest("failed turn"));
    });

    Assert.Equal("Configured provider failure.", exception.Message);
    Assert.Equal(2, provider.GenerationCallCount);
    Assert.Equal("failed turn", provider.Calls[1][^1].Text);
    JsonElement recovered = await SendAsync(client, "unreduced", "recovered turn");

    Assert.Equal(3, provider.GenerationCallCount);
    Assert.Equal(4, recovered.GetProperty("storedMessageCount").GetInt32());
    Assert.Equal(3, recovered.GetProperty("sentMessageCount").GetInt32());
    Assert.Collection(provider.Calls[^1],
      message => Assert.Equal(new MessageSnapshot(ChatRole.User, "committed turn"), message),
      message => Assert.Equal(new MessageSnapshot(ChatRole.Assistant, "answer"), message),
      message => Assert.Equal(new MessageSnapshot(ChatRole.User, "recovered turn"), message));
    AssertSentMessages(recovered, provider.Calls[^1]);
  }

  [Fact]
  public async Task History_IsSharedAcrossSequentialClientsButNotAppInstances()
  {
    TrackingChatClient provider = new();
    await using ContextFactory factory = new(provider);
    using HttpClient firstClient = factory.CreateClient();
    using HttpClient secondClient = factory.CreateClient();
    await SendAsync(firstClient, "unreduced", "first client turn");
    JsonElement shared = await SendAsync(secondClient, "unreduced", "second client turn");

    Assert.Equal(3, shared.GetProperty("sentMessageCount").GetInt32());
    Assert.Equal(4, shared.GetProperty("storedMessageCount").GetInt32());
    Assert.Equal("first client turn", provider.Calls[^1][0].Text);
    Assert.Equal(2, provider.GenerationCallCount);

    TrackingChatClient freshProvider = new();
    await using ContextFactory freshFactory = new(freshProvider);
    using HttpClient freshClient = freshFactory.CreateClient();
    JsonElement fresh = await SendAsync(freshClient, "unreduced", "new app turn");
    Assert.Equal(1, fresh.GetProperty("sentMessageCount").GetInt32());
    Assert.Equal(2, fresh.GetProperty("storedMessageCount").GetInt32());
    Assert.Equal(new MessageSnapshot(ChatRole.User, "new app turn"), Assert.Single(freshProvider.Calls[^1]));
    Assert.Equal(1, freshProvider.GenerationCallCount);
  }

  [Fact]
  public async Task Reset_UndefinedModeDoesNotClearAnyHistory()
  {
    TrackingChatClient provider = new();
    await using ContextFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();
    await SendAsync(client, "unreduced", "retained turn");

    using HttpResponseMessage response = await client.DeleteAsync("/chat/999");
    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    JsonElement next = await SendAsync(client, "unreduced", "next turn");
    Assert.Equal(4, next.GetProperty("storedMessageCount").GetInt32());
    Assert.Equal("retained turn", provider.Calls[^1][0].Text);
    Assert.Equal(2, provider.GenerationCallCount);
  }

  [Fact]
  public async Task ScalarAndOpenApi_DescribeMessageOnlyRequestsAndModeOnlyReset()
  {
    TrackingChatClient provider = new();
    await using ContextFactory factory = new(provider);
    using HttpClient client = factory.CreateClient();

    using HttpResponseMessage scalar = await client.GetAsync("/scalar/v1");
    Assert.Equal(HttpStatusCode.OK, scalar.StatusCode);
    Assert.Equal("text/html", scalar.Content.Headers.ContentType?.MediaType);
    Assert.Contains("openapi/v1.json", await scalar.Content.ReadAsStringAsync());

    using HttpResponseMessage openApi = await client.GetAsync("/openapi/v1.json");
    Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
    JsonElement document = await openApi.Content.ReadFromJsonAsync<JsonElement>();
    JsonElement paths = document.GetProperty("paths");
    foreach (string mode in new[] { "unreduced", "trimmed", "summarized" })
    {
      JsonElement operation = paths.GetProperty($"/chat/{mode}").GetProperty("post");
      JsonElement schema = operation.GetProperty("requestBody").GetProperty("content")
        .GetProperty("application/json").GetProperty("schema");
      string schemaName = schema.GetProperty("$ref").GetString()!.Split('/')[^1];
      JsonElement requestSchema = document.GetProperty("components").GetProperty("schemas").GetProperty(schemaName);
      Assert.Equal("message", Assert.Single(requestSchema.GetProperty("properties").EnumerateObject()).Name);
      Assert.True(operation.GetProperty("responses").TryGetProperty("200", out _));
    }

    JsonElement reset = paths.GetProperty("/chat/{mode}").GetProperty("delete");
    JsonElement parameter = Assert.Single(reset.GetProperty("parameters").EnumerateArray());
    Assert.Equal("mode", parameter.GetProperty("name").GetString());
    Assert.Equal("Send sequential messages and inspect the complete history sent to the provider.",
      paths.GetProperty("/chat/unreduced").GetProperty("post").GetProperty("description").GetString());
    Assert.DoesNotContain("conversationId", document.GetRawText());
    Assert.Equal(0, provider.GenerationCallCount);
  }

  private static async Task<JsonElement> SendAsync(HttpClient client, string mode, string message)
  {
    using HttpResponseMessage response = await client.PostAsJsonAsync(
      $"/chat/{mode}", new ChatDomain.ChatRequest(message));
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    JsonElement result = await response.Content.ReadFromJsonAsync<JsonElement>();
    Assert.Equal(7, result.EnumerateObject().Count());
    Assert.False(result.TryGetProperty("conversationId", out _));
    Assert.Equal(mode, result.GetProperty("mode").GetString());
    Assert.Equal("answer", result.GetProperty("answer").GetString());
    return result;
  }

  private static void AssertSentMessages(JsonElement result, MessageSnapshot[] actual)
  {
    JsonElement[] reported = result.GetProperty("sentMessages").EnumerateArray().ToArray();
    Assert.Equal(actual.Length, result.GetProperty("sentMessageCount").GetInt32());
    Assert.Equal(actual.Length, reported.Length);
    for (int index = 0; index < actual.Length; index++)
    {
      Assert.Equal(actual[index].Role.ToString().ToLowerInvariant(), reported[index].GetProperty("role").GetString());
      Assert.Equal(actual[index].Text, reported[index].GetProperty("text").GetString());
    }
  }

  private sealed class ContextFactory(TrackingChatClient provider) : WebApplicationFactory<ChatContextReduction.ChatContextOptions>
  {
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["ChatContextOptions:RetainedMessageCount"] = "6",
          ["ChatContextOptions:SummarizationThreshold"] = "4"
        });
      });
      builder.ConfigureTestServices(services =>
      {
        services.RemoveAll<IChatClient>();
        services.AddSingleton<IChatClient>(provider);
      });
    }
  }

  private sealed record MessageSnapshot(ChatRole Role, string Text);

  private sealed class TrackingChatClient(int? summaryCallNumber = null, int? failCallNumber = null) : IChatClient
  {
    public List<MessageSnapshot[]> Calls { get; } = [];
    public int GenerationCallCount => Calls.Count;

    public Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      Calls.Add([.. messages.Select(message => new MessageSnapshot(message.Role, message.Text ?? string.Empty))]);
      if (GenerationCallCount == failCallNumber)
      {
        return Task.FromException<ChatResponse>(new InvalidOperationException("Configured provider failure."));
      }

      string text = GenerationCallCount == summaryCallNumber ? "summary marker" : "answer";
      return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text))
      {
        FinishReason = ChatFinishReason.Stop
      });
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) =>
      serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
  }
}
