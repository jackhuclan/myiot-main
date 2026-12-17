using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace VgAutoDrill.Infrastructure.Plugin;

public static class HostBuilderExtensions
{
    private static Action<HostBuilderContext, IServiceCollection> _configurePlugins = (hostBuilderContext, services) =>
    {
        var options = hostBuilderContext.Configuration.GetSection(nameof(PluginSetupOptions)).Get<PluginSetupOptions>();
        if (options == null) return;

        var plugins = PluginSetupSelector.LoadFrom(options);
        if (plugins.Any())
        {
            var configBuilder = new ConfigurationBuilder();
            configBuilder.SetFileProvider(hostBuilderContext.HostingEnvironment.ContentRootFileProvider)
                        .AddConfiguration(hostBuilderContext.Configuration, true);

            foreach (var plugin in plugins)
            {
                plugin.Install(services, configBuilder);
            }

            hostBuilderContext.Configuration = configBuilder.Build();
            services.AddSingleton(hostBuilderContext.Configuration);
        }
    };

    /// <summary>
    /// make sure to call this method just before calling Build() on the HostBuilder.
    /// </summary>
    public static IHostBuilder UsePlugins(this IHostBuilder hostBuilder)
    {
        return hostBuilder.ConfigureServices(HostBuilderExtensions._configurePlugins);
    }

    public static IServiceCollection UsePlugins(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(nameof(PluginSetupOptions)).Get<PluginSetupOptions>();
        if (options == null) return services;

        var plugins = PluginSetupSelector.LoadFrom(options);
        if (plugins.Any())
        {
            var configBuilder = new ConfigurationBuilder();
            configBuilder.AddConfiguration(configuration, true);

            foreach (var plugin in plugins)
            {
                plugin.Install(services, configBuilder);
            }

            services.AddSingleton(configBuilder.Build());
        }

        return services;
    }
}
