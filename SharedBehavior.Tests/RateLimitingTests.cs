using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FakeChatClientTool;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class RateLimitingTests
{
  [Theory]
  [InlineData(1)]
  [InlineData(3)]
  public async Task ProtectedChat_ExcessRequestsFromAnotherClientDoNotCallProvider(int permitLimit)
  {
    await using RateLimitingFactory factory = new(apiPermitLimit: permitLimit);
    using HttpClient client = factory.CreateClient();
    using HttpClient anotherClient = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();

    Assert.Equal(0, provider.GetStats().TotalCalls);
    for (int request = 0; request < permitLimit; request++)
    {
      using HttpResponseMessage response = await client.PostAsJsonAsync(
        "/chat/protected", new { message = "hello" }, cancellationToken: TestContext.Current.CancellationToken);
      JsonElement json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);

      Assert.Equal(HttpStatusCode.OK, response.StatusCode);
      Assert.Equal("hello", json.GetProperty("answer").GetString());
      Assert.Equal("answer", Assert.Single(json.EnumerateObject()).Name);
    }

    FakeChatClientStats beforeRejection = provider.GetStats();
    Assert.Equal(permitLimit, beforeRejection.TotalCalls);
    Assert.Equal(permitLimit, beforeRejection.SuccessfulCalls);
    Assert.Equal(0, beforeRejection.FailedCalls);

    for (int request = 0; request < 2; request++)
    {
      using HttpResponseMessage response = await anotherClient.PostAsJsonAsync(
        "/chat/protected", new { message = "this request must not reach the provider" }, cancellationToken: TestContext.Current.CancellationToken);
      JsonElement json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);

      Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
      Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
      Assert.Equal(429, json.GetProperty("status").GetInt32());
      Assert.Equal("api", json.GetProperty("source").GetString());
      Assert.InRange(response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0, 1, 3600);
      Assert.Equal(beforeRejection, provider.GetStats());
    }
  }

  [Fact]
  public async Task UnprotectedChat_ExceedsApiAllowanceThenReturnsProviderRejection()
  {
    await using RateLimitingFactory factory = new();
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();

    for (int request = 0; request < 5; request++)
    {
      using HttpResponseMessage response = await client.PostAsJsonAsync(
        "/chat/unprotected", new { message = "hello" }, cancellationToken: TestContext.Current.CancellationToken);
      Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    using HttpResponseMessage rejected = await client.PostAsJsonAsync(
      "/chat/unprotected", new { message = "hello" }, cancellationToken: TestContext.Current.CancellationToken);
    JsonElement json = await rejected.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
    Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
    Assert.Equal(429, json.GetProperty("status").GetInt32());
    Assert.Equal("provider", json.GetProperty("source").GetString());
    Assert.Contains("Effective limit: 5 requests per 60-second evaluation window",
      json.GetProperty("detail").GetString());
    Assert.Null(rejected.Headers.RetryAfter);
    FakeChatClientStats stats = provider.GetStats();
    Assert.Equal(6, stats.TotalCalls);
    Assert.Equal(5, stats.SuccessfulCalls);
    Assert.Equal(1, stats.FailedCalls);
  }

  [Fact]
  public async Task ProtectedChat_AdmittedRequestCanStillBeRejectedByProvider()
  {
    await using RateLimitingFactory factory = new(providerLimitPerMinute: 1);
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();

    using HttpResponseMessage first = await client.PostAsJsonAsync(
      "/chat/protected", new { message = "hello" }, cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, first.StatusCode);

    using HttpResponseMessage second = await client.PostAsJsonAsync(
      "/chat/protected", new { message = "hello" }, cancellationToken: TestContext.Current.CancellationToken);
    JsonElement json = await second.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    Assert.Equal("provider", json.GetProperty("source").GetString());
    Assert.Equal(2, provider.GetStats().TotalCalls);
    Assert.Equal(1, provider.GetStats().FailedCalls);
  }

  [Fact]
  public async Task ScalarAndOpenApi_DescribeBothChatPathsWithoutCallingProvider()
  {
    await using RateLimitingFactory factory = new();
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();

    using HttpResponseMessage scalar = await client.GetAsync("/scalar/v1", cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, scalar.StatusCode);
    Assert.Equal("text/html", scalar.Content.Headers.ContentType?.MediaType);
    string scalarHtml = await scalar.Content.ReadAsStringAsync(cancellationToken: TestContext.Current.CancellationToken);
    Assert.Contains("scalar.aspnetcore.js", scalarHtml);
    Assert.Contains("openapi/v1.json", scalarHtml);

    using HttpResponseMessage stats = await client.GetAsync("/stats", cancellationToken: TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.NotFound, stats.StatusCode);

    JsonElement document = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json", cancellationToken: TestContext.Current.CancellationToken);
    JsonElement paths = document.GetProperty("paths");
    Assert.False(paths.TryGetProperty("/stats", out _));
    foreach (string path in new[] { "/chat/unprotected", "/chat/protected" })
    {
      JsonElement operation = paths.GetProperty(path).GetProperty("post");
      Assert.True(operation.GetProperty("responses").TryGetProperty("200", out _));
      Assert.True(operation.GetProperty("responses").TryGetProperty("429", out _));
    }

    Assert.Contains("source: provider", paths.GetProperty("/chat/unprotected")
      .GetProperty("post").GetProperty("description").GetString());
    Assert.Contains("Retry-After", paths.GetProperty("/chat/protected")
      .GetProperty("post").GetProperty("description").GetString());
    Assert.Equal(0, provider.GetStats().TotalCalls);
  }

  private sealed class RateLimitingFactory(int apiPermitLimit = 3, int providerLimitPerMinute = 5)
    : WebApplicationFactory<RateLimiting.RateLimitingOptions>
  {
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["FakeChatClientOptions:Scenario"] = nameof(FakeChatClientScenario.RequestRateLimited),
          ["FakeChatClientOptions:LatencyMs"] = "0",
          ["FakeChatClientOptions:RequestLimitPerMinute"] = providerLimitPerMinute.ToString(),
          ["FakeChatClientOptions:RequestEvaluationWindowSeconds"] = "60",
          ["RateLimitingOptions:PermitLimit"] = apiPermitLimit.ToString(),
          ["RateLimitingOptions:Window"] = "01:00:00"
        });
      });
    }
  }
}
