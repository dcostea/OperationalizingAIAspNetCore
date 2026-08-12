using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FakeChatClientTool;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class AIEndpointObservabilityTests
{
  [Fact]
  public async Task Chat_EmitsTelemetryWithoutPromptOrResponseContent()
  {
    await using AIEndpointObservabilityFactory factory = new();
    using HttpClient client = factory.CreateClient();
    const string SensitiveContent = "private-customer-prompt-7319";

    using HttpResponseMessage chatResponse = await client.PostAsJsonAsync("/chat", new
    {
      message = SensitiveContent
    });
    JsonElement telemetry = await client.GetFromJsonAsync<JsonElement>("/telemetry");
    string serializedTelemetry = telemetry.GetRawText();

    Assert.Equal(HttpStatusCode.OK, chatResponse.StatusCode);
    Assert.NotEmpty(telemetry.EnumerateArray());
    Assert.DoesNotContain(SensitiveContent, serializedTelemetry, StringComparison.Ordinal);
    Assert.DoesNotContain("content", serializedTelemetry, StringComparison.OrdinalIgnoreCase);
    Assert.All(telemetry.EnumerateArray(), activity =>
    {
      Assert.False(string.IsNullOrWhiteSpace(activity.GetProperty("traceId").GetString()));
      Assert.False(string.IsNullOrWhiteSpace(activity.GetProperty("spanId").GetString()));
    });
  }

  private sealed class AIEndpointObservabilityFactory :
    WebApplicationFactory<AIEndpointObservability.Program>
  {
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["FakeChatClientOptions:Scenario"] = FakeChatClientScenario.None.ToString(),
          ["FakeChatClientOptions:LatencyMs"] = "0"
        });
      });
    }
  }
}