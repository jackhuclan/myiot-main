using Microsoft.Extensions.Hosting;

namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 宿主启动时自动加载配置中 Dynamic 模式的插件。
/// </summary>
internal sealed class PluginManagerHostedService : IHostedService
{
    private readonly IPluginManager _manager;

    public PluginManagerHostedService(IPluginManager manager)
    {
        _manager = manager;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _manager.LoadConfiguredPlugins();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
