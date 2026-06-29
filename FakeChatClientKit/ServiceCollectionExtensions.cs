using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FakeChatClientKit;

public static class ServiceCollectionExtensions
{
  public static IServiceCollection AddFakeChatClient(
    this IServiceCollection services,
    Action<FakeChatClientOptions> configureOptions)
  {
    FakeChatClientOptions options = new();
    configureOptions(options);

    services.TryAddSingleton(serviceProvider => new FakeChatClient(options));
    services.TryAddSingleton<IChatClient>(serviceProvider => serviceProvider.GetRequiredService<FakeChatClient>());
    return services;
  }
}
