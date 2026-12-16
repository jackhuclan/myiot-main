using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace VgAutoDrill.Infrastructure.Plugin;

public static class PluginSetupServiceCollectionExtensions
{
    public static void AddPlugin(this IServiceCollection services, IConfigurationManager configuration)
    {
        foreach (var plugin in PluginSetupSelector.LoadFrom(configuration))
        {
            plugin.Install(services, configuration);
        }
    }
}
