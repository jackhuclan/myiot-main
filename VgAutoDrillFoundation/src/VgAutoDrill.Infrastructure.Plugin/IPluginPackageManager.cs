namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// NuGet 包插件统一运行时：负责本地 .nupkg 插件包的发现、枚举、依赖解析、安装、
/// 加载、卸载与重载（基于可回收 <see cref="System.Runtime.Loader.AssemblyLoadContext"/> 与独立服务容器）。
/// </summary>
public interface IPluginPackageManager : IDisposable, IAsyncDisposable
{
    /// <summary>
    /// 当前已加载的插件句柄快照。
    /// </summary>
    IReadOnlyCollection<PluginHandle> Plugins { get; }

    /// <summary>
    /// 插件包加载开始时触发（参数为本次加载使用的包配置条目）。
    /// </summary>
    event Action<PluginPackageEntry>? Loading;

    /// <summary>
    /// 插件包加载完成并注册到管理器后触发。
    /// </summary>
    event Action<PluginPackageEntry>? Loaded;

    /// <summary>
    /// 插件包卸载开始时触发（参数为被卸载插件的包配置条目）。
    /// </summary>
    event Action<PluginPackageEntry>? UnLoading;

    /// <summary>
    /// 插件包卸载完成（已从管理器移除并释放插件资源）后触发。
    /// </summary>
    event Action<PluginPackageEntry>? UnLoaded;

    /// <summary>
    /// 按包 ID（<see cref="PluginPackageEntry.PackageId"/>）查找已加载的插件。
    /// </summary>
    PluginHandle? Find(string packageId);

    /// <summary>
    /// 从本地 NuGet 包源（存放 .nupkg 的目录）发现插件包：
    /// 直接读取包内元数据与 lib 程序集流，不落盘解压；
    /// 同包多版本按版本从高到低探测并保留最高兼容版本，同插件名跨包冲突记入错误。
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">包源目录不存在。</exception>
    PluginDiscoveryResult Discover(string packageSource);

    /// <summary>
    /// 解析依赖闭包并安装包到独立插件目录，然后动态加载入口程序集。
    /// 仅支持 Enabled=true 的条目；相同 PackageId 的插件包已加载时抛出异常。
    /// </summary>
    Task<PluginHandle> LoadPackageAsync(PluginPackageEntry entry, CancellationToken cancellationToken = default);

    /// <summary>
    /// 读取宿主配置 PluginPackageOptions 中所有 Enabled=true 的包插件并加载，已加载的条目跳过；
    /// 单个包失败只记录日志，不影响其它插件与宿主启动。
    /// </summary>
    Task<IReadOnlyCollection<PluginHandle>> LoadConfiguredPackagesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 按包 ID 卸载指定插件，插件不存在时返回 false。
    /// </summary>
    Task<bool> UnloadAsync(string packageId);

    /// <summary>
    /// 按包 ID 卸载并重新解析、安装、加载指定包插件。
    /// </summary>
    Task<PluginHandle> ReloadPackageAsync(string packageId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 按包 ID 从指定插件的独立容器解析服务。
    /// </summary>
    T? GetService<T>(string packageId) where T : class;
}
