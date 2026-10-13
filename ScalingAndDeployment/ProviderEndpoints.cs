using Microsoft.Extensions.Options;
using Serilog;

namespace ScalingAndDeployment;

public static class ProviderEndpoints
{
  public static void Map(WebApplication app)
  {
    app.MapGet("/health/ready", () => TypedResults.Ok(new { status = "ready", role = "provider" }));

    app.MapPost("/provider/{route}/chat", async Task<IResult> (
      string route,
      ChatDomain.ChatRequest request,
      ProviderCapacity capacity,
      IOptions<ProviderSimulatorOptions> options,
      CancellationToken cancellationToken) =>
    {
      if (!capacity.TryAcquire())
      {
        Log.Warning("[PROVIDER CAPACITY] Rejected request on {Route}", route);
        return TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests,
          title: "Provider capacity reached",
          detail: "The shared provider simulator has no concurrency permit available.");
      }

      try
      {
        int latency = route.Equals("secondary", StringComparison.OrdinalIgnoreCase)
          ? options.Value.SecondaryLatencyMs
          : options.Value.PrimaryLatencyMs;
        await Task.Delay(latency, cancellationToken);

        Log.Information("[PROVIDER] {Route} completed after {LatencyMs} ms", route, latency);
        return TypedResults.Ok(new ProviderResponse(
          $"{route} answer: {request.Message}", route, latency));
      }
      finally
      {
        capacity.Release();
      }
    });
  }
}

public sealed record ProviderResponse(string Answer, string Provider, int LatencyMs);
