namespace DemoContract;

/// <summary>
/// 插件展示信息契约（可选）。
/// 插件在 Install 中把实现注册为 IPluginInfo 后，宿主可在加载后通过
/// PluginHandle.GetService&lt;IPluginInfo&gt;() 读取并展示；
/// 未实现该契约的插件仍可正常动态加载，宿主回退展示基础信息。
/// </summary>
public interface IPluginInfo
{
    /// <summary>插件显示名称。</summary>
    string DisplayName { get; }

    /// <summary>插件版本。</summary>
    string Version { get; }

    /// <summary>插件功能说明。</summary>
    string Description { get; }
}
