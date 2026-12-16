namespace VgAutoDrill.Infrastructure.Plugin;

public class PluginEntry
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
    /// 插件名称
    /// </summary>
    public string PluginName { get; set; } = string.Empty;
    /// <summary>
    /// 加载方式：Static 启动期加载（默认），Dynamic 运行期由 IPluginManager 加载
    /// </summary>
    public PluginLoadMode LoadMode { get; set; } = PluginLoadMode.Static;
}
