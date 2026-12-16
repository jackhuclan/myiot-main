using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace VgAutoDrill.Infrastructure.Plugin;

public static class PluginRuntimeServiceCollectionExtensions
{
    /// <summary>
    /// 注册动态插件运行时管理器。未调用本方法时宿主行为与静态加载模式完全一致。
    /// </summary>
    /// <param name="services">宿主服务集合。</param>
    /// <param name="configuration">宿主配置；为空时使用容器中的 IConfiguration。</param>
    public static IServiceCollection AddPluginRuntime(this IServiceCollection services, IConfiguration? configuration = null)
    {
        services.TryAddSingleton<IPluginManager>(sp =>
        {
            var config = configuration
                         ?? sp.GetService<IConfiguration>()
                         ?? new ConfigurationBuilder().Build();
            return new PluginManager(config, sp.GetService<ILogger<PluginManager>>());
        });

        services.AddHostedService<PluginManagerHostedService>();
        return services;
    }
}
