namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 插件基础信息契约，描述插件入口的标识、位置与展示元数据。
/// </summary>
public interface IPluginInfo
{
    /// <summary>
    /// 插件所在程序集文件名。
    /// </summary>
    string AssemblyFileName { get; set; }

    /// <summary>
    /// 插件功能说明。
    /// </summary>
    string Description { get; set; }

    /// <summary>
    /// 插件显示名称。
    /// </summary>
    string DisplayName { get; set; }

    /// <summary>
    /// 是否启用该插件。
    /// </summary>
    bool Enabled { get; set; }

    /// <summary>
    /// 插件加载模式（静态启动加载或动态包加载兼容标记）。
    /// </summary>
    PluginLoadMode LoadMode { get; set; }

    /// <summary>
    /// 插件所在目录。
    /// </summary>
    string PluginDirectory { get; set; }

    /// <summary>
    /// 插件名称（与插件安装类名一致）。
    /// </summary>
    string PluginName { get; set; }

    /// <summary>
    /// 插件版本。
    /// </summary>
    string Version { get; set; }
}
