using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FakeChatClientTool;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ResponseCache;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class ResponseCacheEndpointTests
{
  [Fact]
  public async Task Chat_ExactHitAcrossHttpClientsSkipsProviderWhileParaphraseMisses()
  {
    await using ResponseCacheFactory factory = new();
    using HttpClient firstClient = factory.CreateClient();
    using HttpClient secondClient = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();
    Assert.Empty(factory.Services.GetServices<IEmbeddingGenerator<string, Embedding<float>>>());
    Assert.Equal(0, provider.GetStats().TotalCalls);

    using HttpResponseMessage first = await firstClient.PostAsJsonAsync("/chat", new { message = "explain retries" }, cancellationToken: TestContext.Current.CancellationToken);
    await AssertChatResponseAsync(first, "explain retries");
    FakeChatClientStats afterFirst = provider.GetStats();
    Assert.Equal(1, afterFirst.TotalCalls);
    Assert.Equal(1, afterFirst.SuccessfulCalls);

    using HttpResponseMessage exact = await secondClient.PostAsJsonAsync("/chat", new { message = "explain retries" }, cancellationToken: TestContext.Current.CancellationToken);
    await AssertChatResponseAsync(exact, "explain retries");
    Assert.Equal(afterFirst, provider.GetStats());

    using HttpResponseMessage paraphrase = await firstClient.PostAsJsonAsync("/chat", new { message = "describe retries" }, cancellationToken: TestContext.Current.CancellationToken);
    await AssertChatResponseAsync(paraphrase, "describe retries");
    Assert.Equal(2, provider.GetStats().TotalCalls);
    Assert.Equal(2, provider.GetStats().SuccessfulCalls);
    Assert.Equal(0, provider.GetStats().FailedCalls);
  }

  [Theory]
  [InlineData(FakeChatClientScenario.TruncatedResponse, "expl")]
  [InlineData(FakeChatClientScenario.ContentFilteredResponse, "")]
  public async Task Chat_IncompleteAnswersAreNotCached(FakeChatClientScenario scenario, string answer)
  {
    await using ResponseCacheFactory factory = new(scenario);
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();

    for (int call = 1; call <= 2; call++)
    {
      using HttpResponseMessage response = await client.PostAsJsonAsync("/chat", new { message = "explain retries" }, cancellationToken: TestContext.Current.CancellationToken);
      await AssertChatResponseAsync(response, answer);
      Assert.Equal(call, provider.GetStats().TotalCalls);
    }
  }

  [Fact]
  public async Task ScalarAndOpenApi_DescribeExactCachingWithoutProviderWork()
  {
    await using ResponseCacheFactory factory = new();
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();

    using HttpResponseMessage scalar = await client.GetAsync("/scalar/v1", cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, scalar.StatusCode);
    Assert.Equal("text/html", scalar.Content.Headers.ContentType?.MediaType);
    Assert.Contains("openapi/v1.json", await scalar.Content.ReadAsStringAsync(cancellationToken: TestContext.Current.CancellationToken));

    using HttpResponseMessage openApi = await client.GetAsync("/openapi/v1.json", cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
    JsonElement document = await openApi.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);
    JsonElement paths = document.GetProperty("paths");
    JsonElement operation = paths.GetProperty("/chat").GetProperty("post");
    Assert.Equal("Chat", operation.GetProperty("operationId").GetString());
    Assert.False(operation.TryGetProperty("summary", out _));
    Assert.Equal("Repeat identical text: MISS calls the fake chat client, ITEM CACHED stores the answer, and HIT skips chat work. No real AI calls.",
      operation.GetProperty("description").GetString());
    Assert.True(operation.GetProperty("responses").TryGetProperty("200", out _));
    Assert.False(paths.TryGetProperty("/stats", out _));
    Assert.Equal(0, provider.GetStats().TotalCalls);
  }

  private static async Task AssertChatResponseAsync(HttpResponseMessage response, string answer)
  {
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    JsonElement json = await response.Content.ReadFromJsonAsync<JsonElement>();
    Assert.Equal("answer", Assert.Single(json.EnumerateObject()).Name);
    Assert.Equal(answer, json.GetProperty("answer").GetString());
  }

  private sealed class ResponseCacheFactory(FakeChatClientScenario scenario = FakeChatClientScenario.None)
    : WebApplicationFactory<CacheOptions>
  {
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["FakeChatClientOptions:Scenario"] = scenario.ToString(),
          ["FakeChatClientOptions:LatencyMs"] = "0",
          ["FakeChatClientOptions:TruncatedResponseCharacterLimit"] = "4",
          ["CacheOptions:CacheDuration"] = "00:05:00"
        }));
    }
  }
}
