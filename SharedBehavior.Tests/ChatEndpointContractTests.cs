using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FakeChatClientTool;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class ChatEndpointContractTests
{
  [Fact]
  public async Task ChatResponse_RetainsAnswerAndFinishReasonOnly()
  {
    await using NoResiliencyFactory factory = new(FakeChatClientScenario.None);
    using HttpClient client = factory.CreateClient();

    using HttpResponseMessage response = await client.PostAsJsonAsync("/chat", new { message = "hello" }, cancellationToken: TestContext.Current.CancellationToken);
    JsonElement json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal(2, json.EnumerateObject().Count());
    Assert.Equal("hello", json.GetProperty("answer").GetString());
    Assert.Equal("stop", json.GetProperty("finish_reason").GetString());
  }

  private sealed class NoResiliencyFactory(FakeChatClientScenario scenario) : WebApplicationFactory<NoResiliency.Program>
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
          ["FakeChatClientOptions:Randomness"] = "1"
        });
      });
    }
  }
}
