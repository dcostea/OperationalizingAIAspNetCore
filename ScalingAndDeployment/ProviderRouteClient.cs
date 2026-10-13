using Microsoft.Extensions.Options;
using System.Net.Http.Json;

namespace ScalingAndDeployment;

public sealed class ProviderRouteClient(HttpClient httpClient, IOptions<DeploymentOptions> options)
{
  public async Task<HttpResponseMessage> SendAsync(
    string route,
    ChatDomain.ChatRequest request,
    CancellationToken cancellationToken)
  {
    string baseUrl = options.Value.ProviderBaseUrl.TrimEnd('/');
    return await httpClient.PostAsJsonAsync($"{baseUrl}/provider/{route}/chat", request, cancellationToken);
  }
}
