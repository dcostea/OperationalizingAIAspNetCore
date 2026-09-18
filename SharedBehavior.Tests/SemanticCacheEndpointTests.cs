using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FakeChatClientTool;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SemanticResponseCache;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class SemanticCacheEndpointTests
{
  [Fact]
  public async Task Chat_ExactAndSemanticHitsAvoidProviderWorkWhileUnrelatedPromptMisses()
  {
    await using SemanticCacheFactory factory = new();
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();
    CountingEmbeddingGenerator embeddings = Assert.IsType<CountingEmbeddingGenerator>(
      Assert.Single(factory.Services.GetServices<IEmbeddingGenerator<string, Embedding<float>>>()));

    Assert.Equal(0, embeddings.CallCount);
    Assert.Equal(0, provider.GetStats().TotalCalls);
    using HttpResponseMessage first = await client.PostAsJsonAsync("/chat", new { message = "explain retries" });
    await AssertChatResponseAsync(first, "explain retries");
    Assert.Equal(1, embeddings.CallCount);
    FakeChatClientStats afterFirst = provider.GetStats();
    Assert.Equal(1, afterFirst.TotalCalls);
    Assert.Equal(1, afterFirst.SuccessfulCalls);
    Assert.Equal(0, afterFirst.FailedCalls);

    using HttpResponseMessage exact = await client.PostAsJsonAsync("/chat", new { message = "explain retries" });
    await AssertChatResponseAsync(exact, "explain retries");
    Assert.Equal(1, embeddings.CallCount);
    Assert.Equal(afterFirst, provider.GetStats());

    using HttpResponseMessage semantic = await client.PostAsJsonAsync("/chat", new { message = "describe retries" });
    await AssertChatResponseAsync(semantic, "explain retries");
    Assert.Equal(2, embeddings.CallCount);
    Assert.Equal(afterFirst, provider.GetStats());

    using HttpResponseMessage unrelated = await client.PostAsJsonAsync("/chat", new { message = "weather" });
    await AssertChatResponseAsync(unrelated, "weather");
    Assert.Equal(3, embeddings.CallCount);
    FakeChatClientStats afterUnrelated = provider.GetStats();
    Assert.Equal(2, afterUnrelated.TotalCalls);
    Assert.Equal(2, afterUnrelated.SuccessfulCalls);
    Assert.Equal(0, afterUnrelated.FailedCalls);
  }

  [Fact]
  public async Task Chat_BlankAnswersAreNotCached()
  {
    await using SemanticCacheFactory factory = new();
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();

    for (int call = 1; call <= 2; call++)
    {
      using HttpResponseMessage response = await client.PostAsJsonAsync("/chat", new { message = " " });
      await AssertChatResponseAsync(response, " ");
      Assert.Equal(call, provider.GetStats().TotalCalls);
    }
  }

  [Theory]
  [InlineData(FakeChatClientScenario.TruncatedResponse, "expl", "desc")]
  [InlineData(FakeChatClientScenario.ContentFilteredResponse, "", "")]
  public async Task Chat_IncompleteResponsesAreNotCached(
    FakeChatClientScenario scenario, string firstAnswer, string paraphraseAnswer)
  {
    await using SemanticCacheFactory factory = new(scenario);
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();
    CountingEmbeddingGenerator embeddings = factory.Services.GetRequiredService<CountingEmbeddingGenerator>();

    for (int call = 1; call <= 2; call++)
    {
      using HttpResponseMessage response = await client.PostAsJsonAsync("/chat", new { message = "explain retries" });
      await AssertChatResponseAsync(response, firstAnswer);
      Assert.Equal(call, embeddings.CallCount);
      Assert.Equal(call, provider.GetStats().TotalCalls);
    }

    using HttpResponseMessage paraphrase = await client.PostAsJsonAsync("/chat", new { message = "describe retries" });
    await AssertChatResponseAsync(paraphrase, paraphraseAnswer);
    Assert.Equal(3, embeddings.CallCount);
    Assert.Equal(3, provider.GetStats().TotalCalls);
    Assert.Equal(3, provider.GetStats().SuccessfulCalls);
    Assert.Equal(0, provider.GetStats().FailedCalls);
  }

  [Fact]
  public async Task ScalarAndOpenApi_DescribeSemanticCacheWithoutEmbeddingOrProviderWork()
  {
    await using SemanticCacheFactory factory = new();
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();
    CountingEmbeddingGenerator embeddings = factory.Services.GetRequiredService<CountingEmbeddingGenerator>();

    using HttpResponseMessage scalar = await client.GetAsync("/scalar/v1");
    Assert.Equal(HttpStatusCode.OK, scalar.StatusCode);
    Assert.Equal("text/html", scalar.Content.Headers.ContentType?.MediaType);
    string html = await scalar.Content.ReadAsStringAsync();
    Assert.Contains("scalar.aspnetcore.js", html);
    Assert.Contains("openapi/v1.json", html);

    using HttpResponseMessage openApi = await client.GetAsync("/openapi/v1.json");
    Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
    JsonElement document = await openApi.Content.ReadFromJsonAsync<JsonElement>();
    JsonElement operation = document.GetProperty("paths").GetProperty("/chat").GetProperty("post");
    Assert.Equal("Reuse complete answers: exact lookup first, then semantic lookup.",
      operation.GetProperty("summary").GetString());
    Assert.Equal("Repeat a prompt, then paraphrase it, and inspect the exact and semantic cache logs.",
      operation.GetProperty("description").GetString());
    Assert.True(operation.GetProperty("responses").TryGetProperty("200", out _));
    Assert.False(document.GetProperty("paths").TryGetProperty("/stats", out _));
    Assert.Equal(0, embeddings.CallCount);
    Assert.Equal(0, provider.GetStats().TotalCalls);
  }

  private static async Task AssertChatResponseAsync(
    HttpResponseMessage response, string answer)
  {
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    JsonElement json = await response.Content.ReadFromJsonAsync<JsonElement>();
    Assert.Equal("answer", Assert.Single(json.EnumerateObject()).Name);
    Assert.Equal(answer, json.GetProperty("answer").GetString());
  }

  private sealed class SemanticCacheFactory(FakeChatClientScenario scenario = FakeChatClientScenario.None)
    : WebApplicationFactory<SemanticCacheOptions>
  {
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["FakeChatClientOptions:Scenario"] = scenario.ToString(),
          ["FakeChatClientOptions:LatencyMs"] = "0",
          ["FakeChatClientOptions:TruncatedResponseCharacterLimit"] = "4",
          ["SemanticCacheOptions:SimilarityThreshold"] = "0.9",
          ["SemanticCacheOptions:CacheDuration"] = "01:00:00",
          ["OpenAI:ApiKey"] = null
        });
      });
      builder.ConfigureTestServices(services =>
      {
        services.RemoveAll<IEmbeddingGenerator<string, Embedding<float>>>();
        services.AddSingleton<CountingEmbeddingGenerator>();
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(
          serviceProvider => serviceProvider.GetRequiredService<CountingEmbeddingGenerator>());
      });
    }
  }

  private sealed class CountingEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
  {
    private int _callCount;

    public int CallCount => Volatile.Read(ref _callCount);

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
      IEnumerable<string> values,
      EmbeddingGenerationOptions? options = null,
      CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      Interlocked.Increment(ref _callCount);
      GeneratedEmbeddings<Embedding<float>> embeddings =
      [
        .. values.Select(value => new Embedding<float>(
          value == "weather" ? new float[] { 0, 1 } : new float[] { 1, 0 }))
      ];

      return Task.FromResult(embeddings);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
      serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
  }
}
