namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 动态插件句柄，卸载后 IsLoaded 变为 false，Services 置空。
/// </summary>
public sealed class PluginHandle
{
    internal PluginHandle(PluginEntry options, string pluginFilePath)
    {
        Options = options;
        PluginFilePath = pluginFilePath;
    }

    public PluginEntry Options { get; }

    public string PluginName => Options.PluginName;

    public string PluginFilePath { get; }

    /// <summary>
    /// 插件是否处于已加载状态。
    /// </summary>
    public bool IsLoaded { get; internal set; }

    /// <summary>
    /// 插件独立服务容器，未加载或已卸载时为 null。
    /// </summary>
    public IServiceProvider? Services { get; internal set; }

    /// <summary>
    /// 从插件容器解析服务。
    /// </summary>
    public T? GetService<T>() where T : class
    {
        return IsLoaded && Services is not null ? (T?)Services.GetService(typeof(T)) : null;
    }
}
