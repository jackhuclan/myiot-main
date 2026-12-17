using Microsoft.Extensions.Hosting;

namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 宿主启动时自动加载配置（PluginPackageOptions）中启用的 NuGet 包插件。
/// </summary>
internal sealed class PluginPackageManagerHostedService : IHostedService
{
    private readonly IPluginPackageManager _packageManager;

    public PluginPackageManagerHostedService(IPluginPackageManager packageManager)
    {
        _packageManager = packageManager;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _packageManager.LoadConfiguredPackagesAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
