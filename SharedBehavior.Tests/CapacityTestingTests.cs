using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using CapacityTesting;
using FakeChatClientTool;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class CapacityTestingTests
{
  private static CancellationToken TestToken => TestContext.Current.CancellationToken;

  [Fact]
  public async Task Api_ReturnsServingReplica()
  {
    await using ApiFactory apiFactory = new();
    using HttpClient apiClient = apiFactory.CreateClient();

    using HttpResponseMessage response = await apiClient.PostAsJsonAsync(
      "/chat", new CapacityRequest("capacity test"), TestToken);
    JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(TestToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("test-replica", body.GetProperty("replica").GetString());
    Assert.Equal("capacity test", body.GetProperty("answer").GetString());
    FakeChatClient fake = Assert.IsType<FakeChatClient>(apiFactory.Services.GetRequiredService<IChatClient>());
    Assert.Equal(FakeChatClientScenario.None, fake.Scenario);
    Assert.Equal(1, fake.GetStats().TotalCalls);
    Assert.Equal(1, fake.GetStats().SuccessfulCalls);
  }

  [Theory]
  [InlineData(FakeChatClientScenario.None)]
  [InlineData(FakeChatClientScenario.SlowResponse)]
  public async Task Api_BindsFakeScenarioFromConfiguration(FakeChatClientScenario scenario)
  {
    await using ApiFactory apiFactory = new(scenario: scenario);
    FakeChatClient fake = Assert.IsType<FakeChatClient>(apiFactory.Services.GetRequiredService<IChatClient>());

    Assert.Equal(scenario, fake.Scenario);
    Assert.Equal(0, fake.GetStats().TotalCalls);
  }

  [Fact]
  public async Task Api_ForwardsUserMessageAndReturnsChatClientText()
  {
    List<ChatMessage>? received = null;
    bool canBeCanceled = false;
    StubChatClient chatClient = new((messages, _, cancellationToken) =>
    {
      received = messages.ToList();
      canBeCanceled = cancellationToken.CanBeCanceled;
      return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Client-generated answer")));
    });
    await using ApiFactory apiFactory = new(chatClient: chatClient);
    using HttpClient client = apiFactory.CreateClient();

    using HttpResponseMessage response = await client.PostAsJsonAsync(
      "/chat", new CapacityRequest("How much capacity?"), TestToken);
    JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(TestToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.NotNull(received);
    ChatMessage message = Assert.Single(received);
    Assert.Equal(ChatRole.User, message.Role);
    Assert.Equal("How much capacity?", message.Text);
    Assert.True(canBeCanceled);
    Assert.Equal("Client-generated answer", body.GetProperty("answer").GetString());
    Assert.Equal("test-replica", body.GetProperty("replica").GetString());
  }

  [Fact]
  public async Task Api_ClientFailureReleasesPermitForNextRequest()
  {
    int calls = 0;
    StubChatClient chatClient = new((_, _, _) => Interlocked.Increment(ref calls) == 1
      ? Task.FromException<ChatResponse>(new InvalidOperationException("Controlled client failure"))
      : Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Recovered answer"))));
    await using ApiFactory apiFactory = new(chatClient: chatClient);
    using HttpClient client = apiFactory.CreateClient();
    ReplicaCapacity permits = apiFactory.Services.GetRequiredService<ReplicaCapacity>();

    InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
    {
      using HttpResponseMessage response = await client.PostAsJsonAsync(
        "/chat", new CapacityRequest("first call"), TestToken);
    });
    Assert.Equal("Controlled client failure", failure.Message);
    Assert.Equal(1, permits.CurrentCount);

    using HttpResponseMessage next = await client.PostAsJsonAsync(
      "/chat", new CapacityRequest("next call"), TestToken);
    JsonElement body = await next.Content.ReadFromJsonAsync<JsonElement>(TestToken);
    Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    Assert.Equal("Recovered answer", body.GetProperty("answer").GetString());
    Assert.Equal(2, calls);
    Assert.Equal(1, permits.CurrentCount);
  }

  [Fact]
  public async Task Api_ExposesScalarAndChatOpenApi()
  {
    await using ApiFactory apiFactory = new();
    using HttpClient client = apiFactory.CreateClient();

    using HttpResponseMessage scalar = await client.GetAsync("/scalar/v1", TestToken);
    string html = await scalar.Content.ReadAsStringAsync(TestToken);
    Assert.Equal(HttpStatusCode.OK, scalar.StatusCode);
    Assert.Equal("text/html", scalar.Content.Headers.ContentType?.MediaType);
    Assert.Contains("openapi/v1.json", html);

    using HttpResponseMessage openApi = await client.GetAsync("/openapi/v1.json", TestToken);
    JsonElement document = await openApi.Content.ReadFromJsonAsync<JsonElement>(TestToken);
    Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
    JsonElement chat = document.GetProperty("paths").GetProperty("/chat").GetProperty("post");
    Assert.StartsWith("Send one chat request", chat.GetProperty("summary").GetString());
    Assert.True(chat.GetProperty("requestBody").GetProperty("content").TryGetProperty("application/json", out _));
    Assert.True(chat.GetProperty("responses").GetProperty("200").GetProperty("content")
      .TryGetProperty("application/json", out _));
    Assert.True(chat.GetProperty("responses").TryGetProperty("429", out _));
  }

  [Theory]
  [InlineData(1)]
  [InlineData(2)]
  [InlineData(3)]
  public async Task Api_ConfiguresConcurrencyAndRefusesChangesWhileBusy(int limit)
  {
    await using ApiFactory factory = new();
    using HttpClient client = factory.CreateClient();
    ReplicaCapacity capacity = factory.Services.GetRequiredService<ReplicaCapacity>();
    using HttpResponseMessage configured = await client.PostAsync(
      $"/capacity?maxConcurrency={limit}", null, TestToken);
    JsonElement settings = await configured.Content.ReadFromJsonAsync<JsonElement>(TestToken);
    Assert.Equal(HttpStatusCode.OK, configured.StatusCode);
    Assert.Equal(limit, settings.GetProperty("maxConcurrency").GetInt32());
    Assert.Equal("test-replica", settings.GetProperty("replica").GetString());
    Assert.Equal(limit, capacity.CurrentCount);

    for (int index = 0; index < limit; index++) Assert.True(capacity.TryEnter(TestToken));
    try
    {
      using HttpResponseMessage rejected = await client.PostAsJsonAsync(
        "/chat", new CapacityRequest("full replica"), TestToken);
      Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
      using HttpResponseMessage busy = await client.PostAsync(
        $"/capacity?maxConcurrency={(limit == 3 ? 1 : 3)}", null, TestToken);
      Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
      Assert.Equal(limit, capacity.MaxConcurrency);
      Assert.Equal(0, capacity.CurrentCount);
    }
    finally
    {
      capacity.Release(limit);
    }

    using HttpResponseMessage accepted = await client.PostAsJsonAsync(
      "/chat", new CapacityRequest("free permit"), TestToken);
    Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    int nextLimit = limit == 1 ? 3 : 1;
    using HttpResponseMessage resized = await client.PostAsync(
      $"/capacity?maxConcurrency={nextLimit}", null, TestToken);
    Assert.Equal(HttpStatusCode.OK, resized.StatusCode);
    Assert.Equal(nextLimit, capacity.MaxConcurrency);
    Assert.Equal(nextLimit, capacity.CurrentCount);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(-1)]
  [InlineData(4)]
  public async Task Api_RejectsUnsupportedConcurrencyWithoutChangingCapacity(int limit)
  {
    await using ApiFactory factory = new();
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsync(
      $"/capacity?maxConcurrency={limit}", null, TestToken);
    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal(1, factory.Services.GetRequiredService<ReplicaCapacity>().MaxConcurrency);
    FakeChatClient fake = Assert.IsType<FakeChatClient>(factory.Services.GetRequiredService<IChatClient>());
    Assert.Equal(0, fake.GetStats().TotalCalls);
  }

  [Fact]
  public async Task Api_ConfiguringOneReplicaDoesNotChangeAnother()
  {
    await using ApiFactory first = new();
    await using ApiFactory second = new();
    using HttpClient client = first.CreateClient();
    using HttpResponseMessage response = await client.PostAsync(
      "/capacity?maxConcurrency=3", null, TestToken);
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal(3, first.Services.GetRequiredService<ReplicaCapacity>().CurrentCount);
    Assert.Equal(1, second.Services.GetRequiredService<ReplicaCapacity>().CurrentCount);
  }

  [Fact]
  public async Task Api_ServesCapacityPageAndAllowsThePrimaryLocalOrigin()
  {
    await using ApiFactory factory = new();
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage page = await client.GetAsync("/", TestToken);
    string html = await page.Content.ReadAsStringAsync(TestToken);
    Assert.Equal(HttpStatusCode.OK, page.StatusCode);
    Assert.DoesNotContain("id=\"compare\"", html);
    Assert.Contains("id=\"clear-results\"", html);
    Assert.Contains("app.js", html);
    Assert.Contains("max=\"100\" value=\"60\"", html);
    Assert.Contains("id=\"max-concurrency\"", html);
    Assert.DoesNotContain("id=\"provider\"", html);

    using HttpRequestMessage preflight = new(HttpMethod.Options, "/capacity");
    preflight.Headers.Add("Origin", "http://localhost:61384");
    preflight.Headers.Add("Access-Control-Request-Method", "POST");
    preflight.Headers.Add("Access-Control-Request-Headers", "content-type");
    using HttpResponseMessage allowed = await client.SendAsync(preflight, TestToken);
    Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
    Assert.Equal("http://localhost:61384", Assert.Single(allowed.Headers.GetValues("Access-Control-Allow-Origin")));
  }

  [Theory]
  [InlineData(1)]
  [InlineData(2)]
  [InlineData(3)]
  public async Task Api_RejectsWorkBeyondReplicaConcurrency(int maxConcurrency)
  {
    await using ApiFactory apiFactory = new(maxConcurrency: maxConcurrency);
    using HttpClient client = apiFactory.CreateClient();
    ReplicaCapacity permits = apiFactory.Services.GetRequiredService<ReplicaCapacity>();
    FakeChatClient fake = Assert.IsType<FakeChatClient>(apiFactory.Services.GetRequiredService<IChatClient>());
    Assert.Equal(maxConcurrency, permits.CurrentCount);

    for (int index = 0; index < maxConcurrency; index++)
    {
      Assert.True(permits.TryEnter(TestToken));
    }

    try
    {
      using HttpResponseMessage rejected = await client.PostAsJsonAsync(
        "/chat", new CapacityRequest("no free permit"), TestToken);
      JsonElement body = await rejected.Content.ReadFromJsonAsync<JsonElement>(TestToken);

      Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
      Assert.Equal("API capacity reached", body.GetProperty("title").GetString());
      Assert.Equal(0, permits.CurrentCount);
      Assert.Equal(0, fake.GetStats().TotalCalls);
    }
    finally
    {
      permits.Release(maxConcurrency);
    }

    using HttpResponseMessage accepted = await client.PostAsJsonAsync(
      "/chat", new CapacityRequest("permit available again"), TestToken);
    Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    Assert.Equal(maxConcurrency, permits.CurrentCount);
    Assert.Equal(1, fake.GetStats().SuccessfulCalls);
  }

  [Fact]
  public async Task Api_CancellationReleasesPermitForNextRequest()
  {
    await using ApiFactory apiFactory = new(latencyMs: 30_000);
    using HttpClient client = apiFactory.CreateClient();
    ReplicaCapacity permits = apiFactory.Services.GetRequiredService<ReplicaCapacity>();
    FakeChatClient fake = Assert.IsType<FakeChatClient>(apiFactory.Services.GetRequiredService<IChatClient>());

    for (int call = 1; call <= 2; call++)
    {
      using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
      Task<HttpResponseMessage> pending = client.PostAsJsonAsync(
        "/chat", new CapacityRequest($"cancel call {call}"), cancellation.Token);
      try
      {
        await WaitUntilAsync(() => permits.CurrentCount == 0 && fake.GetStats().TotalCalls == call);
        Assert.False(pending.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
          using HttpResponseMessage response = await pending.WaitAsync(TimeSpan.FromSeconds(5), TestToken);
        });
        await WaitUntilAsync(() => permits.CurrentCount == 1);
        Assert.Equal(0, fake.GetStats().SuccessfulCalls);
      }
      finally
      {
        cancellation.Cancel();
      }
    }

    Assert.Equal(2, fake.GetStats().TotalCalls);
    Assert.Equal(1, permits.CurrentCount);
  }

  [Fact]
  public async Task Api_ReplicasHaveIndependentPermits()
  {
    await using ApiFactory firstFactory = new(replica: "api-1");
    await using ApiFactory secondFactory = new(replica: "api-2");
    using HttpClient firstClient = firstFactory.CreateClient();
    using HttpClient secondClient = secondFactory.CreateClient();
    ReplicaCapacity firstPermits = firstFactory.Services.GetRequiredService<ReplicaCapacity>();
    ReplicaCapacity secondPermits = secondFactory.Services.GetRequiredService<ReplicaCapacity>();
    Assert.NotSame(firstPermits, secondPermits);
    Assert.True(firstPermits.TryEnter(TestToken));

    try
    {
      using HttpResponseMessage first = await firstClient.PostAsJsonAsync(
        "/chat", new CapacityRequest("full replica"), TestToken);
      using HttpResponseMessage second = await secondClient.PostAsJsonAsync(
        "/chat", new CapacityRequest("independent replica"), TestToken);
      JsonElement body = await second.Content.ReadFromJsonAsync<JsonElement>(TestToken);

      Assert.Equal(HttpStatusCode.TooManyRequests, first.StatusCode);
      Assert.Equal(HttpStatusCode.OK, second.StatusCode);
      Assert.Equal("api-2", body.GetProperty("replica").GetString());
      Assert.Equal(0, firstPermits.CurrentCount);
      Assert.Equal(1, secondPermits.CurrentCount);
    }
    finally
    {
      firstPermits.Release();
    }
  }

  private static async Task WaitUntilAsync(Func<bool> condition)
  {
    using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
    deadline.CancelAfter(TimeSpan.FromSeconds(5));
    while (!condition())
    {
      await Task.Delay(10, deadline.Token);
    }
  }

  private sealed class ApiFactory(
    int latencyMs = 1, int maxConcurrency = 1, string replica = "test-replica", IChatClient? chatClient = null,
    FakeChatClientScenario scenario = FakeChatClientScenario.None)
    : WebApplicationFactory<CapacityTesting.Program>
  {
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.Sources.Clear();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["Capacity:Replica"] = replica,
          ["Capacity:MaxConcurrency"] = maxConcurrency.ToString(),
          ["FakeChatClientOptions:Scenario"] = scenario.ToString(),
          ["FakeChatClientOptions:LatencyMs"] = latencyMs.ToString(),
          ["Serilog:MinimumLevel:Default"] = "Warning"
        });
      });
      builder.ConfigureTestServices(services =>
      {
        if (chatClient is not null)
        {
          services.RemoveAll<IChatClient>();
          services.AddChatClient(chatClient);
        }
      });
    }
  }

  private sealed class StubChatClient(Func<IEnumerable<ChatMessage>, ChatOptions?, CancellationToken, Task<ChatResponse>> respond)
    : IChatClient
  {
    public Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
      => respond(messages, options, cancellationToken);

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
      => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
  }
}
