namespace VgAutoDrill.Infrastructure.Plugin;

public class PluginEntry : IPluginInfo
{
    public bool Enabled { get; set; } = false;
    /// <summary>
    /// 插件所在目录
    /// </summary>
    public string PluginDirectory { get; set; } = AppDomain.CurrentDomain.BaseDirectory;
    /// <summary>
    /// 插件所在程序集文件名
    /// </summary>
    public string AssemblyFileName { get; set; } = "*.dll";
    /// <summary>
    /// 表示安装项的入口程序类型的名称。
    /// </summary>
    public string SetupItemName { get; set; } = string.Empty;

    string IPluginInfo.PluginName
    {
        get => SetupItemName;
        set => SetupItemName = value;
    }
    /// <summary>
    /// 插件显示名称
    /// </summary>
    public string DisplayName { get; set; } = string.Empty;
    /// <summary>
    /// 插件版本
    /// </summary>
    public string Version { get; set; } = string.Empty;
    /// <summary>
    /// 插件描述
    /// </summary>
    public string Description { get; set; } = string.Empty;
    /// <summary>
    /// 插件所在的路径
    /// </summary>
    public string PluginPath { get; set; } = string.Empty;
}
