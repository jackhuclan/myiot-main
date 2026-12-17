namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// NuGet 包插件配置条目：从本地 .nupkg 源解析依赖闭包并安装到独立包缓存目录后动态加载。
/// </summary>
public sealed class PluginPackageEntry
{
    /// <summary>
    /// 表示安装项的入口程序类型的名称。
    /// </summary>
    public string SetupItemName { get; set; } = string.Empty;

    /// <summary>
    /// NuGet 包 ID（根包，其 lib 资产中包含插件入口程序集）。
    /// </summary>
    public string PackageId { get; set; } = string.Empty;

    /// <summary>
    /// 要加载的精确包版本；为空时取源中最高稳定版（无稳定版时取最高版本）。
    /// </summary>
    public string PackageVersion { get; set; } = string.Empty;

    /// <summary>
    /// 包描述，加载时从 NuGet 包 nuspec 的 description 节点读取；缺失或为空时为空字符串。
    /// </summary>
    public string PackageDescription { get; set; } = string.Empty;

    /// <summary>
    /// 本地包源：存放 .nupkg 的目录，或单个 .nupkg 文件路径；相对路径基于宿主程序目录解析。
    /// 单个文件路径时，其所在目录同时作为依赖包查找目录。
    /// </summary>
    public string PackageSource { get; set; } = string.Empty;

    /// <summary>
    /// 包路径：发现流程填充 .nupkg 文件完整路径，加载成功后更新为已安装的入口程序集路径。
    /// </summary>
    public string PackagePath { get; set; } = string.Empty;

    /// <summary>
    /// 包缓存目录（全局包目录布局 {cache}/{id}/{version}）；为空时使用 {宿主目录}/plugins-cache。
    /// </summary>
    public string? PackageCache { get; set; }

    /// <summary>
    /// 入口程序集文件名（如 MyPlugin.dll）；为空时按“程序集名=包 ID，或 lib 目录中唯一 DLL”自动推断。
    /// </summary>
    public string? EntryAssembly { get; set; }

    /// <summary>
    /// 选择 lib 资产所用目标框架（如 net6.0/net8.0）；为空时使用宿主运行时对应的 net{主版本}.0。
    /// </summary>
    public string? TargetFramework { get; set; }

    /// <summary>
    /// 包名称。
    /// </summary>
    public string? PackageName { get; set; }

    /// <summary>
    /// 是否启用；保持与 <see cref="PluginEntry"/> 一致的显式启用语义，默认 false。
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// 是否强制重新安装：为 true 时跳过插件缓存中“已存在且已安装的同名 NuGet 包可直接复用”的判断，
    /// 无论缓存是否存在都重新解压并安装；默认 false，保持原有缓存复用行为。
    /// </summary>
    public bool ForceReinstall { get; set; }

    /// <summary>
    /// 是否复用宿主容器：为 true 且宿主提供 ServiceCollection 时，插件服务与配置注册直接写入宿主 ServiceCollection，
    /// 插件配置覆盖同名宿主配置并替换宿主集合中的 IConfiguration 注册；为 false（或宿主未提供 ServiceCollection）时
    /// 创建独立 ServiceCollection。默认 true。
    /// </summary>
    public bool ReuseHostContainer { get; set; } = true;
}
