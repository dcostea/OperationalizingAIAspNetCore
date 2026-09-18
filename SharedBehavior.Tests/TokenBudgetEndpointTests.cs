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

public sealed class TokenBudgetEndpointTests
{
  [Fact]
  public async Task Chat_ExhaustedBudgetRejectsRepeatedPromptWithoutCallingProviderAgain()
  {
    await using TokenBudgetFactory factory = new();
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();
    string[] prompts = [new string('a', 20), new string('b', 20), new string('c', 20)];

    Assert.Equal(0, provider.GetStats().TotalCalls);
    foreach (string prompt in prompts)
    {
      using HttpResponseMessage response = await client.PostAsJsonAsync("/chat", new { message = prompt });
      JsonElement json = await response.Content.ReadFromJsonAsync<JsonElement>();

      Assert.Equal(HttpStatusCode.OK, response.StatusCode);
      Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
      Assert.Equal(2, json.EnumerateObject().Count());
      Assert.Equal(prompt, json.GetProperty("answer").GetString());
      Assert.Equal("stop", json.GetProperty("finish_reason").GetString());
    }

    FakeChatClientStats beforeRejection = provider.GetStats();
    Assert.Equal(3, beforeRejection.TotalCalls);
    Assert.Equal(3, beforeRejection.SuccessfulCalls);
    Assert.Equal(0, beforeRejection.FailedCalls);
    Assert.Equal(15, beforeRejection.EstimatedInputTokenCount);
    Assert.Equal(15, beforeRejection.EstimatedOutputTokenCount);

    using HttpResponseMessage rejected = await client.PostAsJsonAsync(
      "/chat", new { message = prompts[0] });
    JsonElement problem = await rejected.Content.ReadFromJsonAsync<JsonElement>();
    AssertLocalBudgetProblem(rejected, problem);
    Assert.Contains("Chat-token budget exhausted: 10 estimated", problem.GetProperty("detail").GetString());
    Assert.False(rejected.Headers.Contains("Retry-After"));
    Assert.Equal(beforeRejection, provider.GetStats());
  }

  [Fact]
  public async Task Chat_AdmitsDifferentPromptSizesAndDoesNotTruncateProviderResponse()
  {
    await using TokenBudgetFactory factory = new();
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();
    const string shortPrompt = "1234";
    const string longPrompt = "abcdefghijklmnopqrstuvwx";

    using HttpResponseMessage shortResponse = await client.PostAsJsonAsync("/chat", new { message = shortPrompt });
    using HttpResponseMessage longResponse = await client.PostAsJsonAsync("/chat", new { message = longPrompt });
    JsonElement shortJson = await shortResponse.Content.ReadFromJsonAsync<JsonElement>();
    JsonElement longJson = await longResponse.Content.ReadFromJsonAsync<JsonElement>();

    Assert.Equal(HttpStatusCode.OK, shortResponse.StatusCode);
    Assert.Equal(shortPrompt, shortJson.GetProperty("answer").GetString());
    Assert.Equal("stop", shortJson.GetProperty("finish_reason").GetString());
    Assert.Equal(HttpStatusCode.OK, longResponse.StatusCode);
    Assert.Equal(longPrompt, longJson.GetProperty("answer").GetString());
    Assert.Equal("stop", longJson.GetProperty("finish_reason").GetString());

    FakeChatClientStats stats = provider.GetStats();
    Assert.Equal(2, stats.TotalCalls);
    Assert.Equal(2, stats.SuccessfulCalls);
    Assert.Equal(0, stats.FailedCalls);
    Assert.Equal(7, stats.EstimatedInputTokenCount);
    Assert.Equal(7, stats.EstimatedOutputTokenCount);
  }

  [Fact]
  public async Task Chat_OversizedPromptIsRejectedWithoutProviderWork()
  {
    await using TokenBudgetFactory factory = new();
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();
    FakeChatClientStats beforeRequest = provider.GetStats();
    Assert.Equal(0, beforeRequest.TotalCalls);

    using HttpResponseMessage response = await client.PostAsJsonAsync(
      "/chat", new { message = new string('a', 104) });
    JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>();

    AssertLocalBudgetProblem(response, problem);
    Assert.Equal("Token estimate 31 exceeds the 30-token window budget.",
      problem.GetProperty("detail").GetString());
    Assert.False(response.Headers.Contains("Retry-After"));
    Assert.Equal(beforeRequest, provider.GetStats());
  }

  [Fact]
  public async Task ScalarAndOpenApi_DescribeApiBudgetWithoutCallingProvider()
  {
    await using TokenBudgetFactory factory = new();
    using HttpClient client = factory.CreateClient();
    FakeChatClient provider = factory.Services.GetRequiredService<FakeChatClient>();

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
    Assert.Equal("Reserve estimated chat tokens before provider work.", operation.GetProperty("summary").GetString());
    Assert.Equal("Exhausted token budgets return 429 before the provider runs.",
      operation.GetProperty("description").GetString());
    Assert.True(operation.GetProperty("responses").TryGetProperty("200", out _));
    Assert.True(operation.GetProperty("responses").TryGetProperty("429", out _));
    Assert.Equal(0, provider.GetStats().TotalCalls);
  }

  private static void AssertLocalBudgetProblem(HttpResponseMessage response, JsonElement problem)
  {
    Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    Assert.Equal(429, problem.GetProperty("status").GetInt32());
    Assert.Equal("The request was rejected by the API chat-token budget - the provider was not called.",
      problem.GetProperty("title").GetString());
  }

  private sealed class TokenBudgetFactory : WebApplicationFactory<TokenBudgetControl.TokenBudgetOptions>
  {
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["FakeChatClientOptions:Scenario"] = nameof(FakeChatClientScenario.None),
          ["FakeChatClientOptions:LatencyMs"] = "0",
          ["TokenBudgetOptions:TokensPerWindow"] = "30",
          ["TokenBudgetOptions:EstimatedOutputTokens"] = "5",
          ["TokenBudgetOptions:Window"] = "01:00:00"
        });
      });
    }
  }
}
