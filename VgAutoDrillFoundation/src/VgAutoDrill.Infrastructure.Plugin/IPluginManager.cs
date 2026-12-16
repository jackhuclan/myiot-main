namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 动态插件运行时管理器：在宿主运行期间加载、卸载、重载动态插件。
/// </summary>
public interface IPluginManager : IDisposable, IAsyncDisposable
{
    /// <summary>
    /// 当前已加载的动态插件句柄快照。
    /// </summary>
    IReadOnlyCollection<PluginHandle> Plugins { get; }

    /// <summary>
    /// 按插件名称查找已加载的动态插件。
    /// </summary>
    PluginHandle? Find(string pluginName);

    /// <summary>
    /// 按配置条目动态加载插件；要求 Enabled=true 且 LoadMode=Dynamic。
    /// </summary>
    PluginHandle Load(PluginEntry entry);

    /// <summary>
    /// 加载宿主配置中所有 Enabled=true 且 LoadMode=Dynamic 的插件，已加载的条目跳过。
    /// </summary>
    IReadOnlyCollection<PluginHandle> LoadConfiguredPlugins();

    /// <summary>
    /// 卸载指定插件，插件不存在时返回 false。
    /// </summary>
    Task<bool> UnloadAsync(string pluginName);

    /// <summary>
    /// 卸载并重新加载指定插件，返回新的句柄。
    /// </summary>
    Task<PluginHandle> ReloadAsync(string pluginName);

    /// <summary>
    /// 从指定动态插件的容器解析服务。
    /// </summary>
    T? GetService<T>(string pluginName) where T : class;
}
