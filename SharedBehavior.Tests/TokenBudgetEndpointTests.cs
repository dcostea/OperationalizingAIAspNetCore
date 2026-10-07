using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FakeChatClientTool;
using CostControlMiddleware;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class TokenBudgetEndpointTests
{
  [Fact]
  public async Task UnprotectedChat_ProviderTokenLimitRejectsAfterProviderCall()
  {
    await using TokenBudgetFactory factory = new(providerTokenLimit: 12, apiTokenBudget: 20);
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();
    const string prompt = "Are you AI?";

    Assert.Equal(0, provider.GetStats().TotalCalls);
    for (int request = 0; request < 3; request++)
    {
      using HttpResponseMessage response = await client.PostAsJsonAsync(
        "/chat/unprotected", new { message = prompt }, cancellationToken: TestContext.Current.CancellationToken);
      JsonElement json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);

      Assert.Equal(HttpStatusCode.OK, response.StatusCode);
      Assert.Equal(prompt, json.GetProperty("answer").GetString());
    }

    using HttpResponseMessage rejected = await client.PostAsJsonAsync(
      "/chat/unprotected", new { message = prompt }, cancellationToken: TestContext.Current.CancellationToken);
    JsonElement problem = await rejected.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
    Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
    Assert.Equal("provider", problem.GetProperty("source").GetString());
    Assert.Equal("The AI provider rejected the request with 429 Too Many Requests.",
      problem.GetProperty("title").GetString());
    Assert.Contains("Limit: 12; current: 12; requested: 4; projected: 16.",
      problem.GetProperty("detail").GetString());

    FakeChatClientStats stats = provider.GetStats();
    Assert.Equal(4, stats.TotalCalls);
    Assert.Equal(3, stats.SuccessfulCalls);
    Assert.Equal(1, stats.FailedCalls);
    Assert.Equal(12, stats.EstimatedTokensInCurrentWindow);
  }

  [Fact]
  public async Task ProtectedChat_ApiTokenBudgetRejectsWithoutProviderCall()
  {
    await using TokenBudgetFactory factory = new(providerTokenLimit: 100, apiTokenBudget: 20);
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();
    const string prompt = "Are you AI?";

    for (int request = 0; request < 2; request++)
    {
      using HttpResponseMessage admitted = await client.PostAsJsonAsync(
        "/chat/protected", new { message = prompt }, cancellationToken: TestContext.Current.CancellationToken);
      Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
    }

    FakeChatClientStats beforeRejection = provider.GetStats();
    using HttpResponseMessage rejected = await client.PostAsJsonAsync(
      "/chat/protected", new { message = prompt }, cancellationToken: TestContext.Current.CancellationToken);
    JsonElement problem = await rejected.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);

    AssertLocalBudgetProblem(rejected, problem);
    Assert.Equal("api", problem.GetProperty("source").GetString());
    Assert.Contains("only 6 of 20 remain", problem.GetProperty("detail").GetString());
    Assert.Equal(beforeRejection, provider.GetStats());
  }

  [Fact]
  public async Task ProtectedChat_AdmittedRequestCanStillHitProviderTokenLimit()
  {
    await using TokenBudgetFactory factory = new(providerTokenLimit: 4, apiTokenBudget: 30);
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();
    const string prompt = "Are you AI?";

    using HttpResponseMessage admitted = await client.PostAsJsonAsync(
      "/chat/protected", new { message = prompt }, cancellationToken: TestContext.Current.CancellationToken);
    using HttpResponseMessage rejected = await client.PostAsJsonAsync(
      "/chat/protected", new { message = prompt }, cancellationToken: TestContext.Current.CancellationToken);
    JsonElement problem = await rejected.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
    Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
    Assert.Equal("provider", problem.GetProperty("source").GetString());
    Assert.Equal(2, provider.GetStats().TotalCalls);
    Assert.Equal(1, provider.GetStats().FailedCalls);
  }

  [Fact]
  public async Task ScalarAndOpenApi_DescribeBothTokenControlsWithoutCallingProvider()
  {
    await using TokenBudgetFactory factory = new();
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();

    using HttpResponseMessage scalar = await client.GetAsync("/scalar/v1", cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, scalar.StatusCode);
    Assert.Equal("text/html", scalar.Content.Headers.ContentType?.MediaType);
    string html = await scalar.Content.ReadAsStringAsync(cancellationToken: TestContext.Current.CancellationToken);
    Assert.Contains("scalar.aspnetcore.js", html);
    Assert.Contains("openapi/v1.json", html);

    using HttpResponseMessage openApi = await client.GetAsync("/openapi/v1.json", cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
    JsonElement document = await openApi.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);
    JsonElement paths = document.GetProperty("paths");
    JsonElement unprotected = paths.GetProperty("/chat/unprotected").GetProperty("post");
    JsonElement protectedOperation = paths.GetProperty("/chat/protected").GetProperty("post");
    Assert.Equal("UnprotectedChat", unprotected.GetProperty("operationId").GetString());
    Assert.Equal("Excess token demand reaches the provider and returns 429 with source: provider.",
      unprotected.GetProperty("description").GetString());
    Assert.Equal("ProtectedChat", protectedOperation.GetProperty("operationId").GetString());
    Assert.Equal("Excess estimated token demand returns 429 with source: api before the provider runs.",
      protectedOperation.GetProperty("description").GetString());
    Assert.True(unprotected.GetProperty("responses").TryGetProperty("429", out _));
    Assert.True(protectedOperation.GetProperty("responses").TryGetProperty("429", out _));
    Assert.Equal(0, provider.GetStats().TotalCalls);
  }

  [Fact]
  public async Task BudgetLogs_ShowReservationAndBothRejectionReasons()
  {
    RecordingLogger logger = new();
    using FakeChatClient provider = new(new FakeChatClientOptions(LatencyMs: 0));
    using IChatClient chatClient = provider.AsBuilder()
      .UseTokenBudget(10, TimeSpan.FromHours(1), 5, logger)
      .Build();

    await chatClient.GetResponseAsync([new(ChatRole.User, "12345678901234567890")],
      cancellationToken: TestContext.Current.CancellationToken);
    await Assert.ThrowsAsync<TokenBudgetRejectedException>(() => chatClient.GetResponseAsync(
      [new(ChatRole.User, "1234")], cancellationToken: TestContext.Current.CancellationToken));
    await Assert.ThrowsAsync<TokenBudgetRejectedException>(() => chatClient.GetResponseAsync(
      [new(ChatRole.User, new string('a', 24))], cancellationToken: TestContext.Current.CancellationToken));

    Assert.Collection(logger.Messages,
      entry => Assert.Equal("[TOKEN BUDGET] ADMITTED — estimate 10 (5 input + 5 output); remaining 0/10; window 3600s", entry),
      entry => Assert.Equal("[TOKEN BUDGET] REJECTED — estimate 6, remaining 0/10; provider skipped", entry),
      entry => Assert.Equal("[TOKEN BUDGET] REJECTED — estimate 11 > window budget 10; provider skipped", entry));
    Assert.Equal(1, provider.GetStats().TotalCalls);
  }

  private sealed class RecordingLogger : ILogger
  {
    public List<string> Messages { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
      Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
  }

  private static void AssertLocalBudgetProblem(HttpResponseMessage response, JsonElement problem)
  {
    Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    Assert.Equal(429, problem.GetProperty("status").GetInt32());
    Assert.Equal("The request was rejected by the API chat-token budget - the provider was not called.",
      problem.GetProperty("title").GetString());
  }

  private sealed class TokenBudgetFactory(
    int providerTokenLimit = 100,
    int apiTokenBudget = 30) : WebApplicationFactory<TokenBudgetControl.TokenBudgetOptions>
  {
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["FakeChatClientOptions:Scenario"] = nameof(FakeChatClientScenario.TokenRateLimited),
          ["FakeChatClientOptions:LatencyMs"] = "0",
          ["FakeChatClientOptions:TokenLimit"] = providerTokenLimit.ToString(),
          ["FakeChatClientOptions:TokenEvaluationWindow"] = "01:00:00",
          ["TokenBudgetOptions:TokensPerWindow"] = apiTokenBudget.ToString(),
          ["TokenBudgetOptions:EstimatedOutputTokens"] = "5",
          ["TokenBudgetOptions:Window"] = "01:00:00"
        });
      });
    }
  }
}
