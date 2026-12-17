using DemoContract;
using VgAutoDrill.Infrastructure.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DemoPlugin;

/// <summary>
/// 插件安装入口。类名需与配置文件中的 SetupItemName 完全一致。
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

        // 附加配置使用独立 builder：文件缺失时留空，格式错误时降级为空配置，
        // 避免污染宿主共享配置或破坏由 DemoPlugin.json 驱动的原有行为。
        IConfiguration extraConfiguration;
        try
        {
            extraConfiguration = new ConfigurationBuilder()
                .SetBasePath(pluginDirectory)
                .AddJsonFile("conf/Extra.json", optional: true, reloadOnChange: false)
                .Build();
        }
        catch (Exception)
        {
            // 可选配置加载失败属于可降级场景，直接沿用 options 的默认值
            extraConfiguration = new ConfigurationBuilder().Build();
        }
        services.Configure<GreetingPluginExtraOptions>(extraConfiguration.GetSection(nameof(GreetingPluginExtraOptions)));

        HasInstalled = true;
        services.AddSingleton<IGreetingPlugin, GreetingPlugin>();
    }
}
