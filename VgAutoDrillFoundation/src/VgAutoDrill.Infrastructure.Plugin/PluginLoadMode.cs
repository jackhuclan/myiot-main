namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 静态插件配置的历史加载方式标记。
/// 单 DLL 动态加载已移除，动态/可热插拔插件统一由 PluginPackageOptions + IPluginPackageManager 提供。
/// </summary>
public enum PluginLoadMode
{
    /// <summary>
    /// 启动期由 UsePlugins() 加载到宿主主容器（默认，保持原有静态加载行为）。
    /// </summary>
    Static = 0,

    /// <summary>
    /// 历史单 DLL 动态模式标记：静态 UsePlugins() 路径会跳过该条目；
    /// 包插件请改用 PluginPackageOptions，不再读取本字段。
    /// </summary>
    Dynamic = 1
}
