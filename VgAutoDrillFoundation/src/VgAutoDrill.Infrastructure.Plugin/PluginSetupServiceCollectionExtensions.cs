using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace VgAutoDrill.Infrastructure.Plugin;

public static class PluginSetupServiceCollectionExtensions
{
    public static void AddPlugin(this IServiceCollection services, IConfigurationManager configuration)
    {
        var options = configuration.GetSection(nameof(PluginSetupOptions)).Get<PluginSetupOptions>();
        if (options is null) return;

        foreach (var plugin in PluginSetupSelector.LoadFrom(options))
        {
            plugin.Install(services, configuration);
        }
    }
}
