using Microsoft.Extensions.Options;
using Serilog;
using System.Net.Http.Json;

namespace ScalingAndDeployment;

public static class ApiEndpoints
{
  public static void Map(WebApplication app)
  {
    app.MapGet("/health/ready", (IOptions<DeploymentOptions> options) =>
      TypedResults.Ok(new
      {
        status = "ready",
        route = options.Value.PrimaryReady ? "primary" : "secondary"
      }));

    app.MapPost("/chat", async Task<IResult> (
      ChatDomain.ChatRequest request,
      ProviderRouteClient provider,
      IOptions<DeploymentOptions> options,
      CancellationToken cancellationToken) =>
    {
      string route = options.Value.PrimaryReady ? "primary" : "secondary";
      using HttpResponseMessage providerResponse = await provider.SendAsync(route, request, cancellationToken);

      if (!providerResponse.IsSuccessStatusCode)
      {
        string detail = await providerResponse.Content.ReadAsStringAsync(cancellationToken);
        Log.Warning("[API] {Route} returned {StatusCode} on {Replica}",
          route, (int)providerResponse.StatusCode, options.Value.Replica);
        return Results.Problem(statusCode: (int)providerResponse.StatusCode,
          title: "Provider request failed", detail: detail);
      }

      ProviderResponse response = (await providerResponse.Content.ReadFromJsonAsync<ProviderResponse>(
        cancellationToken: cancellationToken))!;
      Log.Information("[API] {Route} served by API replica {Replica} in {Region}",
        route, options.Value.Replica, options.Value.Region);

      return TypedResults.Ok(new
      {
        response.Answer,
        route,
        provider = response.Provider,
        provider_latency_ms = response.LatencyMs,
        region = options.Value.Region,
        replica = options.Value.Replica
      });
    });
  }
}
