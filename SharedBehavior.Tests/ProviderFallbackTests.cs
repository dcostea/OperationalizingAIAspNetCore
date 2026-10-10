using FakeChatClientTool;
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
using ProviderFallback;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class ProviderFallbackTests
{
  private static CancellationToken TestToken => TestContext.Current.CancellationToken;
  private const string Prompt = "The shipment arrived late. Support refunded the delivery fee.";

  [Theory]
  [InlineData("OpenAI", "Normal", 0, "OpenAI", "internet")]
  [InlineData("aNtHrOpIc", "Normal", 0, "Anthropic", "internet")]
  [InlineData(null, "Normal", 0, "OpenAI", "internet")]
  [InlineData("", "Normal", 0, "OpenAI", "internet")]
  [InlineData("Unknown", "Normal", 0, "OpenAI", "internet")]
  [InlineData(" Anthropic ", "Normal", 0, "OpenAI", "internet")]
  [InlineData("OpenAI", "InternetUnavailable", 1, "Ollama", "local-network")]
  [InlineData("Anthropic", "InternetUnavailable", 1, "Ollama", "local-network")]
  [InlineData("OpenAI", "InternetAndLanUnavailable", 2, "ONNX", "in-process")]
  [InlineData("Anthropic", "InternetAndLanUnavailable", 2, "ONNX", "in-process")]
  public async Task Scenarios_CallOnlyTheReachedRealStage(string? internet, string scenario, int stage, string provider, string location)
  {
    await using PortabilityFactory factory = new(internet);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await SendAsync(client, scenario);
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestToken);
    Assert.Equal($"Answer from stage {stage + 1}.", body.GetProperty("answer").GetString());
    Assert.Equal(provider, body.GetProperty("provider").GetString());
    Assert.Equal(location, body.GetProperty("location").GetString());
    Assert.Equal(stage > 0, body.GetProperty("fallbackUsed").GetBoolean());
    Assert.Equal([stage], factory.Calls);
    for (int i = 0; i < 3; i++) Assert.Equal(i == stage ? 1 : 0, factory.Resolutions[i]);
    Call call = Assert.Single(factory.Clients[stage].Calls);
    ChatMessage message = Assert.Single(call.Messages);
    Assert.Equal(ChatRole.User, message.Role);
    Assert.Equal(Prompt, message.Text);
    FallbackChatOptions options = Assert.IsType<FallbackChatOptions>(call.Options);
    Assert.Equal(256, options.MaxOutputTokens);
    Assert.Equal(Enum.Parse<FallbackStage>(scenario), options.Scenario);
    Assert.Null(options.ModelId);
    Assert.Null(options.AdditionalProperties);
    Assert.Null(options.ContinuationToken);
    Assert.Null(options.ConversationId);
    Assert.True(call.CancellationToken.CanBeCanceled);
  }

  [Fact]
  public async Task AvailabilityFailures_TryInternetThenLanThenInProcess()
  {
    await using PortabilityFactory factory = new();
    factory.Clients[0].Reply = (_, _) => throw new FakeClientResultException("private provider detail", 503);
    factory.Clients[1].Reply = (_, _) => throw new HttpRequestException("LAN connection refused");
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await SendAsync(client);
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestToken);
    Assert.Equal("ONNX", body.GetProperty("provider").GetString());
    Assert.Equal("Answer from stage 3.", body.GetProperty("answer").GetString());
    Assert.True(body.GetProperty("fallbackUsed").GetBoolean());
    Assert.Equal([0, 1, 2], factory.Calls);
    Assert.Equal([1, 1, 1], factory.Resolutions);
    Assert.All(factory.Clients, provider => Assert.Single(provider.Calls));
  }

  [Fact]
  public async Task ApplicationFailure_DoesNotTryAnotherProvider()
  {
    await using PortabilityFactory factory = new();
    factory.Clients[0].Reply = (_, _) => throw new InvalidOperationException("private application detail");
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await SendAsync(client);
    Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    Assert.DoesNotContain("private application detail", await response.Content.ReadAsStringAsync(TestToken));
    Assert.Equal([0], factory.Calls);
    Assert.Equal([1, 0, 0], factory.Resolutions);
  }

  [Fact]
  public async Task AllUnavailable_Returns503WithoutResolvingAnyProvider()
  {
    await using PortabilityFactory factory = new();
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await SendAsync(client, "AllUnavailable");
    Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    Assert.Contains("No static answer", await response.Content.ReadAsStringAsync(TestToken));
    Assert.Empty(factory.Calls);
    Assert.Equal([0, 0, 0], factory.Resolutions);
  }

  [Fact]
  public async Task AllActualStagesUnavailable_Returns503AfterExactlyThreeCalls()
  {
    await using PortabilityFactory factory = new();
    foreach (StubClient stage in factory.Clients) stage.Reply = (_, _) => throw new HttpRequestException("unavailable");
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await SendAsync(client);
    Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    Assert.Equal([0, 1, 2], factory.Calls);
  }

  [Theory]
  [InlineData(FallbackStage.Normal)]
  [InlineData(FallbackStage.InternetUnavailable)]
  [InlineData(FallbackStage.InternetAndLanUnavailable)]
  [InlineData(FallbackStage.AllUnavailable)]
  public async Task CallerCancellation_BeforeAnyStageDoesNotResolveAProvider(FallbackStage scenario)
  {
    await using PortabilityFactory factory = new();
    IChatClient chatClient = factory.Services.GetRequiredService<IChatClient>();
    using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
    cancellation.Cancel();

    OperationCanceledException exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
      chatClient.GetResponseAsync([new(ChatRole.User, Prompt)],
        new FallbackChatOptions { Scenario = scenario }, cancellation.Token));

    Assert.Equal(cancellation.Token, exception.CancellationToken);
    Assert.Empty(factory.Calls);
    Assert.Equal([0, 0, 0], factory.Resolutions);
  }

  [Theory]
  [InlineData(FallbackStage.Normal, 0)]
  [InlineData(FallbackStage.InternetUnavailable, 1)]
  [InlineData(FallbackStage.InternetAndLanUnavailable, 2)]
  public async Task CallerCancellation_DuringAStageDoesNotAdvanceTheChain(FallbackStage scenario, int stage)
  {
    await using PortabilityFactory factory = new();
    using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
    TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource<ChatResponse> reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
    factory.Clients[stage].Reply = (_, token) =>
    {
      started.SetResult();
      return reply.Task.WaitAsync(token);
    };
    IChatClient chatClient = factory.Services.GetRequiredService<IChatClient>();
    Task<ChatResponse> pending = chatClient.GetResponseAsync([new(ChatRole.User, Prompt)],
      new FallbackChatOptions { Scenario = scenario }, cancellation.Token);

    try
    {
      await AwaitAsync(started.Task);
      Assert.False(pending.IsCompleted);
      cancellation.Cancel();
      OperationCanceledException exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AwaitAsync(pending));

      Assert.Equal(cancellation.Token, exception.CancellationToken);
      Assert.Equal([stage], factory.Calls);
      for (int i = 0; i < 3; i++) Assert.Equal(i == stage ? 1 : 0, factory.Resolutions[i]);
      Assert.Equal(cancellation.Token, Assert.Single(factory.Clients[stage].Calls).CancellationToken);
    }
    finally
    {
      cancellation.Cancel();
      await Record.ExceptionAsync(() => AwaitAsync(pending));
    }
  }

  [Fact]
  public async Task ProviderCancellation_WithoutCallerCancellationAdvancesToLan()
  {
    await using PortabilityFactory factory = new();
    factory.Clients[0].Reply = (_, _) => throw new OperationCanceledException("Provider canceled independently.");
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await SendAsync(client);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestToken);
    Assert.Equal("Ollama", body.GetProperty("provider").GetString());
    Assert.Equal("local-network", body.GetProperty("location").GetString());
    Assert.True(body.GetProperty("fallbackUsed").GetBoolean());
    Assert.Equal("Answer from stage 2.", body.GetProperty("answer").GetString());
    Assert.False(Assert.Single(factory.Clients[0].Calls).CancellationToken.IsCancellationRequested);
    Assert.Equal([0, 1], factory.Calls);
    Assert.Equal([1, 1, 0], factory.Resolutions);
  }

  [Theory]
  [InlineData(408, true)]
  [InlineData(500, true)]
  [InlineData(503, true)]
  [InlineData(400, false)]
  [InlineData(401, false)]
  [InlineData(429, false)]
  public async Task OpenAiHttpFailure_PreservesCurrentAvailabilityClassification(int status, bool fallbackExpected)
  {
    await using PortabilityFactory factory = new();
    factory.Clients[0].Reply = (_, _) => throw new FakeClientResultException("private provider detail", status);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await SendAsync(client);

    Assert.Equal(fallbackExpected ? HttpStatusCode.OK : HttpStatusCode.InternalServerError, response.StatusCode);
    if (fallbackExpected)
    {
      JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestToken);
      Assert.Equal("Ollama", body.GetProperty("provider").GetString());
      Assert.Equal("Answer from stage 2.", body.GetProperty("answer").GetString());
      Assert.True(body.GetProperty("fallbackUsed").GetBoolean());
      Assert.Equal([0, 1], factory.Calls);
      Assert.Equal([1, 1, 0], factory.Resolutions);
    }
    else
    {
      Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
      Assert.DoesNotContain("private provider detail", await response.Content.ReadAsStringAsync(TestToken));
      Assert.Equal([0], factory.Calls);
      Assert.Equal([1, 0, 0], factory.Resolutions);
    }
  }

  [Theory]
  [InlineData("Normal", 0, new[] { 1, 0, 0 }, HttpStatusCode.OK)]
  [InlineData("InternetUnavailable", 0, new[] { 0, 1, 0 }, HttpStatusCode.OK)]
  [InlineData("InternetAndLanUnavailable", 0, new[] { 0, 0, 1 }, HttpStatusCode.OK)]
  [InlineData("AllUnavailable", 0, new[] { 0, 0, 0 }, HttpStatusCode.ServiceUnavailable)]
  [InlineData("Normal", 1, new[] { 1, 1, 0 }, HttpStatusCode.OK)]
  [InlineData("Normal", 2, new[] { 1, 1, 1 }, HttpStatusCode.OK)]
  [InlineData("Normal", 3, new[] { 1, 1, 1 }, HttpStatusCode.ServiceUnavailable)]
  public async Task DependencyInjection_DisposesOnlyReachedAdaptersOnce(
    string scenario, int unavailableStages, int[] expectedResolutions, HttpStatusCode expectedStatus)
  {
    StubClient[] providers;
    await using (PortabilityFactory factory = new())
    {
      providers = factory.Clients;
      for (int i = 0; i < unavailableStages; i++)
        providers[i].Reply = (_, _) => throw new HttpRequestException("Provider unavailable.");
      using HttpClient client = factory.CreateClient();
      using HttpResponseMessage response = await SendAsync(client, scenario);

      Assert.Equal(expectedStatus, response.StatusCode);
      Assert.Equal(expectedResolutions, factory.Resolutions);
      Assert.All(providers, provider => Assert.Equal(0, provider.DisposeCount));

      factory.Services.GetRequiredService<IChatClient>().Dispose();

      Assert.All(providers, provider => Assert.Equal(0, provider.DisposeCount));
      Assert.Equal(expectedResolutions, factory.Resolutions);
    }

    Assert.Equal(expectedResolutions, providers.Select(provider => provider.DisposeCount));
  }

  private static Task AwaitAsync(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestToken);

  private static Task<HttpResponseMessage> SendAsync(HttpClient client, string scenario = "Normal") =>
    client.PostAsJsonAsync($"/chat?scenario={scenario}", new { message = Prompt }, TestToken);

  private static ChatResponse Answer(string text) => new(new ChatMessage(ChatRole.Assistant, text)) { FinishReason = ChatFinishReason.Stop };

  private sealed record Call(ChatMessage[] Messages, ChatOptions? Options, CancellationToken CancellationToken);

  private sealed class StubClient(int stage, List<int> calls) : IChatClient
  {
    public List<Call> Calls { get; } = [];
    public int DisposeCount { get; private set; }
    public Func<ChatOptions?, CancellationToken, Task<ChatResponse>> Reply { get; set; } = (_, _) => Task.FromResult(Answer($"Answer from stage {stage + 1}."));
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
      calls.Add(stage);
      Calls.Add(new([.. messages], options, cancellationToken));
      return Reply(options, cancellationToken);
    }
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() => DisposeCount++;
  }

  private sealed class PortabilityFactory(string? internet = "OpenAI")
    : WebApplicationFactory<ProviderFallback.Program>
  {
    public List<int> Calls { get; } = [];
    public int[] Resolutions { get; } = new int[3];
    private StubClient[]? clients;
    public StubClient[] Clients => clients ??= Enumerable.Range(0, 3).Select(index => new StubClient(index, Calls)).ToArray();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      // Program captures the selection before the host is built.
      builder.UseSetting("AI:InternetProvider", internet);
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.Sources.Clear();
        configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["AI:InternetProvider"] = internet });
      });
      builder.ConfigureTestServices(services =>
      {
        string[] keys = ["INTERNET", "LAN", "IN_PROCESS"];
        for (int i = 0; i < keys.Length; i++)
        {
          int stage = i;
          services.RemoveAllKeyed<IChatClient>(keys[i]);
          services.AddKeyedChatClient(keys[i], _ =>
          {
            Resolutions[stage]++;
            return Clients[stage];
          });
        }
      });
    }
  }
}
