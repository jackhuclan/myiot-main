namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 插件加载方式。
/// </summary>
public enum PluginLoadMode
{
    /// <summary>
    /// 启动期由 AddPlugin()/UsePlugins() 加载到宿主主容器（默认，保持原有静态加载行为）。
    /// </summary>
    Static = 0,

    /// <summary>
    /// 运行期由 IPluginManager 加载到独立容器，支持卸载与重载。
    /// </summary>
    Dynamic = 1
}
