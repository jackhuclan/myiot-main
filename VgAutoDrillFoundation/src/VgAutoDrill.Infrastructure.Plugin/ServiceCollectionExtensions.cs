using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace VgAutoDrill.Infrastructure.Plugin;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// web api的注册插件
    /// </summary>
    /// <param name="services">宿主服务集合。</param>
    /// <param name="configuration"></param>
    public static void AddPlugin(this IServiceCollection services, IConfigurationManager configuration)
    {
        var options = configuration.GetSection(nameof(PluginSetupOptions)).Get<PluginSetupOptions>();
        if (options is null) return;

        foreach (var plugin in PluginSetupSelector.LoadFrom(options))
        {
            plugin.Install(services, configuration);
        }
    }

    /// <summary>
    /// 注册插件运行时（NuGet 包插件的发现/安装/加载/卸载）。未调用本方法时宿主行为与静态加载模式完全一致。
    /// </summary>
    /// <param name="services">宿主服务集合。</param>
    /// <param name="configuration">宿主配置；为空时使用容器中的 IConfiguration。</param>
    public static IServiceCollection AddPluginRuntime(this IServiceCollection services, IConfiguration? configuration = null)
    {
        services.TryAddSingleton<PluginPackageManager>(sp =>
        {
            var config = configuration
                         ?? sp.GetService<IConfiguration>()
                         ?? new ConfigurationBuilder().Build();
            return new PluginPackageManager(config, sp.GetService<ILogger<PluginPackageManager>>(), services);
        });
        services.TryAddSingleton<IPluginPackageManager>(sp => sp.GetRequiredService<PluginPackageManager>());

        services.AddHostedService<PluginPackageManagerHostedService>();
        return services;
    }
}
