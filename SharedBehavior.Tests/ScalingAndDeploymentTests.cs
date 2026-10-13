using ChatDomain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ScalingAndDeployment;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class ScalingAndDeploymentTests
{
  private static CancellationToken TestToken => TestContext.Current.CancellationToken;

  [Fact]
  public async Task Api_UsesPrimaryRouteWhenPrimaryIsReady()
  {
    await using ProviderFactory providerFactory = new();
    await using ApiFactory apiFactory = new(providerFactory.Server.CreateHandler(), primaryReady: true);
    using HttpClient apiClient = apiFactory.CreateClient();

    using HttpResponseMessage response = await apiClient.PostAsJsonAsync(
      "/chat", new ChatRequest("capacity test"), TestToken);
    JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(TestToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("primary", body.GetProperty("route").GetString());
    Assert.Equal("test-replica", body.GetProperty("replica").GetString());
  }

  [Fact]
  public async Task Api_UsesSecondaryRouteWhenPrimaryIsNotReady()
  {
    await using ProviderFactory providerFactory = new();
    await using ApiFactory apiFactory = new(providerFactory.Server.CreateHandler(), primaryReady: false);
    using HttpClient apiClient = apiFactory.CreateClient();

    using HttpResponseMessage response = await apiClient.PostAsJsonAsync(
      "/chat", new ChatRequest("failover test"), TestToken);
    JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(TestToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("secondary", body.GetProperty("route").GetString());
    Assert.Equal("secondary", body.GetProperty("provider").GetString());
  }

  [Fact]
  public async Task Provider_RejectsWorkBeyondSharedConcurrency()
  {
    await using ProviderFactory factory = new(maxConcurrency: 1, latencyMs: 200);
    using HttpClient firstClient = factory.CreateClient();
    using HttpClient secondClient = factory.CreateClient();

    Task<HttpResponseMessage> first = firstClient.PostAsJsonAsync(
      "/provider/primary/chat", new ChatRequest("first"), TestToken);
    await Task.Delay(25, TestToken);
    using HttpResponseMessage second = await secondClient.PostAsJsonAsync(
      "/provider/primary/chat", new ChatRequest("second"), TestToken);
    using HttpResponseMessage firstResponse = await first;

    Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
    Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
  }

  private sealed class ProviderFactory(int maxConcurrency = 2, int latencyMs = 1)
    : WebApplicationFactory<ScalingAndDeployment.Program>
  {
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.UseSetting("ApplicationRole", "Provider");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.Sources.Clear();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["ApplicationRole"] = "Provider",
          ["ProviderSimulator:MaxConcurrency"] = maxConcurrency.ToString(),
          ["ProviderSimulator:PrimaryLatencyMs"] = latencyMs.ToString(),
          ["ProviderSimulator:SecondaryLatencyMs"] = latencyMs.ToString(),
          ["Serilog:MinimumLevel:Default"] = "Warning"
        });
      });
    }
  }

  private sealed class ApiFactory(HttpMessageHandler providerHandler, bool primaryReady)
    : WebApplicationFactory<ScalingAndDeployment.Program>
  {
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.Sources.Clear();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["ApplicationRole"] = "Api",
          ["Deployment:ProviderBaseUrl"] = "http://provider",
          ["Deployment:PrimaryReady"] = primaryReady.ToString(),
          ["Deployment:Region"] = "test-region",
          ["Deployment:Replica"] = "test-replica",
          ["Serilog:MinimumLevel:Default"] = "Warning"
        });
      });
      builder.ConfigureServices(services =>
      {
        services.AddHttpClient<ProviderRouteClient>()
          .ConfigurePrimaryHttpMessageHandler(() => providerHandler);
      });
    }
  }
}
