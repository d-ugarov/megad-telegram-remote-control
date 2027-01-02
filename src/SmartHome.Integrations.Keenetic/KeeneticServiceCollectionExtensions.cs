using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SmartHome.Core.Network;

namespace SmartHome.Integrations.Keenetic;

public static class KeeneticServiceCollectionExtensions
{
    public static IServiceCollection AddKeenetic(this IServiceCollection services)
    {
        services.AddOptions<KeeneticOptions>().BindConfiguration(KeeneticOptions.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<KeeneticOptions>, KeeneticOptionsValidator>();
        services.AddSingleton<INetworkGateway, KeeneticGateway>();

        return services;
    }
}
