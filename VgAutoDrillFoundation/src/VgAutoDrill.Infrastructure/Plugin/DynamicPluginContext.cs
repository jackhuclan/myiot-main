using Microsoft.Extensions.DependencyInjection;

namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 单个动态插件的运行时上下文：可回收加载上下文 + 独立服务容器。
/// </summary>
internal sealed class DynamicPluginContext : IAsyncDisposable
{
    private readonly DynamicPluginLoadContext _loadContext;
    private readonly IPluginSetupItem _setup;
    private readonly ServiceProvider _provider;

    public DynamicPluginContext(
        string pluginFilePath,
        IPluginSetupItem setup,
        ServiceProvider provider,
        DynamicPluginLoadContext loadContext)
    {
        PluginFilePath = pluginFilePath;
        _setup = setup;
        _provider = provider;
        _loadContext = loadContext;
    }

    public string PluginFilePath { get; }

    public IServiceProvider Services => _provider;

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_setup is IDynamicPluginSetup dynamicSetup)
                dynamicSetup.OnUnloading();
        }
        finally
        {
            try
            {
                await _provider.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _loadContext.Unload();
            }
        }
    }
}
