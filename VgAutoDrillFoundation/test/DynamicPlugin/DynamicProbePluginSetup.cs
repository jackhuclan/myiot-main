using DemoContract;
using VgAutoDrill.Infrastructure.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DynamicPlugin;

/// <summary>
/// 测试插件入口：实现 IDynamicPluginSetup，
/// 把生命周期各阶段追加写入配置指定的探针文件，供测试断言调用顺序。
/// </summary>
public sealed class DynamicProbePluginSetup : IPluginSetupItem, IDynamicPluginSetup
{
    private string? _probeFile;
    private string? _throwAt;

    public DynamicProbePluginSetup(PluginSetupDescriptor pluginSetupDescriptor)
    {
        PluginDescriptor = pluginSetupDescriptor;
    }

    public PluginSetupDescriptor PluginDescriptor { get; }

    public void Install(IServiceCollection services, IConfigurationBuilder configurationBuilder)
    {
        var pluginDirectory = Path.GetDirectoryName(PluginDescriptor.PluginFilePath) ?? AppContext.BaseDirectory;
        configurationBuilder.AddJsonFile(
            Path.Combine(pluginDirectory, "DynamicProbePlugin.json"), optional: true, reloadOnChange: false);

        var configuration = configurationBuilder.Build();
        _probeFile = configuration["DynamicProbe:ProbeFile"];
        _throwAt = configuration["DynamicProbe:ThrowAt"];
        AppendProbe("Install");
        ThrowIfConfigured("Install");

        services.AddSingleton<IGreetingPlugin, DynamicGreetingPlugin>();
        services.AddSingleton<IPluginInfo, DynamicPluginInfo>();
    }

    public void OnLoaded(IServiceProvider pluginServices)
    {
        var greeting = pluginServices.GetService<IGreetingPlugin>();
        AppendProbe($"OnLoaded:{greeting?.Greet("loaded")}");
        ThrowIfConfigured("OnLoaded");
    }

    public void OnUnloading()
    {
        AppendProbe("OnUnloading");
        ThrowIfConfigured("OnUnloading");
    }

    private void ThrowIfConfigured(string stage)
    {
        if (string.IsNullOrWhiteSpace(_throwAt)) return;
        if (string.Equals(_throwAt, stage, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"探针插件在 {stage} 阶段按配置模拟失败。");
    }

    private void AppendProbe(string line)
    {
        if (string.IsNullOrWhiteSpace(_probeFile)) return;
        File.AppendAllText(_probeFile, line + Environment.NewLine);
    }
}

internal sealed class DynamicGreetingPlugin : IGreetingPlugin
{
    public string Greet(string name) => $"DynamicProbe:{name}";
}
