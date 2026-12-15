using DemoContract;
using VgAutoDrill.Infrastructure.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DemoPlugin;

/// <summary>
/// 插件安装入口。类名需与配置文件中的 PluginName 完全一致。
/// </summary>
internal class DemoPluginSetup : IPluginSetupItem
{
    public DemoPluginSetup(PluginSetupDescriptor pluginSetupDescriptor)
    {
        PluginDescriptor = pluginSetupDescriptor;
    }

    public PluginSetupDescriptor PluginDescriptor { get; }

    public bool HasInstalled { get; set; }

    public void Install(IServiceCollection services, IConfigurationBuilder configurationBuilder)
    {
        // 插件配置随程序集一起发布，基于插件所在目录定位，避免受宿主工作目录影响
        var pluginDirectory = Path.GetDirectoryName(PluginDescriptor.PluginFilePath) ?? AppContext.BaseDirectory;
        configurationBuilder.AddJsonFile(Path.Combine(pluginDirectory, "DemoPlugin.json"), false);

        var configuration = configurationBuilder.Build();
        services.Configure<GreetingPluginOptions>(configuration.GetSection(nameof(GreetingPluginOptions)));

        HasInstalled = true;
        services.AddSingleton<IGreetingPlugin, GreetingPlugin>();
    }
}
