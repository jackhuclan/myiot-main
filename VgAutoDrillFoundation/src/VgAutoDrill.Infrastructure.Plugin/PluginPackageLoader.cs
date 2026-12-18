using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 已加载的插件程序集与安装类：承载可回收加载上下文、插件安装项及入口描述信息。
/// </summary>
internal sealed class PluginAssemblyHandle
{
    private readonly DynamicPluginLoadContext _loadContext;

    public PluginAssemblyHandle(
        PluginPackageEntry entry,
        string pluginPath,
        string packageDescription,
        DynamicPluginLoadContext loadContext,
        IPluginSetupItem setup,
        PluginEntry descriptorOptions,
        NuGetPluginInstallResult? installResult)
    {
        Entry = entry;
        PluginPath = pluginPath;
        PackageDescription = packageDescription;
        _loadContext = loadContext;
        Setup = setup;
        DescriptorOptions = descriptorOptions;
        InstallResult = installResult;
    }

    public PluginPackageEntry Entry { get; }

    public string PluginPath { get; }

    public string PackageDescription { get; }

    public DynamicPluginLoadContext LoadContext => _loadContext;

    public IPluginSetupItem Setup { get; }

    public PluginEntry DescriptorOptions { get; }

    public NuGetPluginInstallResult? InstallResult { get; }

    public void Unload() => _loadContext.Unload();
}

/// <summary>
/// 配置驱动加载时记录的宿主预注入包 ID，供运行期管理器跳过重复加载。
/// </summary>
internal sealed class PreloadedPluginPackages
{
    public HashSet<string> PackageIds { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Contains(string? packageId)
        => !string.IsNullOrWhiteSpace(packageId) && PackageIds.Contains(packageId);
}

/// <summary>
/// NuGet 包插件公共加载逻辑：配置读取、缓存优先加载与依赖安装加载。
/// 由 BuildServiceProvider() 前的 AddPackages 与运行期 PluginPackageManager 共同复用。
/// </summary>
internal sealed class PluginPackageLoader
{
    private readonly ILogger? _logger;
    private readonly NuGetPluginInstaller _installer;

    public PluginPackageLoader(ILogger? logger = null)
    {
        _logger = logger;
        _installer = new NuGetPluginInstaller(new NuGetLoggerAdapter(logger));
    }

    /// <summary>
    /// 读取 PluginPackageOptions 配置节并返回 Enabled=true 的包条目。
    /// </summary>
    public static IReadOnlyList<PluginPackageEntry> ReadEnabledEntries(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = configuration.GetSection(nameof(PluginPackageOptions)).Get<PluginPackageOptions>();
        if (options is null || options.Count == 0)
            return Array.Empty<PluginPackageEntry>();

        return options.Where(entry => entry is not null && entry.Enabled).ToList();
    }

    public static void ValidateEntry(PluginPackageEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.SetupItemName))
            throw new ArgumentException("SetupItemName 不能为空。", nameof(entry));
        if (string.IsNullOrWhiteSpace(entry.PackageId))
            throw new ArgumentException("PackageId 不能为空。", nameof(entry));
        if (!entry.Enabled)
            throw new InvalidOperationException($"插件 {entry.SetupItemName} 未启用（Enabled=false），不能加载。");
        // 空值表示自动选择版本；非空白时在进入安装/缓存流程前统一校验 NuGet 版本格式
        NuGetPluginInstaller.ValidatePackageVersion(entry);
    }

    /// <summary>
    /// 解析依赖闭包、安装包并动态加载入口程序集。
    /// 校验与去重钩子在安装动作前执行，Loading 回调在通过校验后、解析/安装前触发。
    /// </summary>
    public async Task<PluginAssemblyHandle> LoadPackageAsync(
        PluginPackageEntry entry,
        Action? validateRequest = null,
        Action? onLoading = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ValidateEntry(entry);
        validateRequest?.Invoke();
        onLoading?.Invoke();

        var packageCache = NuGetPluginInstaller.ResolvePackageCache(entry);
        var targetFramework = NuGetPluginInstaller.ResolveTargetFramework(entry.TargetFramework);
        var installResult = await _installer
            .InstallAsync(entry, packageCache, targetFramework, cancellationToken)
            .ConfigureAwait(false);

        return LoadAssembly(
            entry,
            installResult.EntryAssemblyPath,
            installResult.ProbeDirectories,
            entry.PackageDescription,
            installResult);
    }

    /// <summary>
    /// 尝试从插件缓存已解压布局加载；禁用、强制重装、缓存缺失/不完整或加载失败均返回 null，
    /// 不修改条目元数据且已创建的加载上下文会被释放，由调用方回退到安装加载路径。
    /// </summary>
    public async Task<PluginAssemblyHandle?> TryLoadCachedPackageAsync(
        PluginPackageEntry entry,
        Action? validateRequest = null,
        Action? onLoading = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!entry.Enabled) return null;
        // 强制重新安装：跳过缓存直接加载路径，交由 LoadPackageAsync 重新解压安装
        if (entry.ForceReinstall) return null;
        if (string.IsNullOrWhiteSpace(entry.SetupItemName) || string.IsNullOrWhiteSpace(entry.PackageId))
            return null;

        validateRequest?.Invoke();

        NuGetPluginCacheLayout? layout;
        try
        {
            var packageCache = NuGetPluginInstaller.ResolvePackageCache(entry);
            var targetFramework = NuGetPluginInstaller.ResolveTargetFramework(entry.TargetFramework);
            if (!_installer.TryResolveCachedLayout(entry, packageCache, targetFramework, out layout)
                || layout is null)
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "解析插件 {PluginName} 的包缓存布局失败，回退到解压安装路径。", entry.SetupItemName);
            return null;
        }

        onLoading?.Invoke();
        try
        {
            return LoadAssembly(
                entry,
                layout.EntryAssemblyPath,
                layout.ProbeDirectories,
                layout.PackageDescription,
                installResult: null);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "从包缓存加载插件 {PluginName} 失败，回退到解压安装路径。", entry.SetupItemName);
            return null;
        }
    }

    private static PluginAssemblyHandle LoadAssembly(
        PluginPackageEntry entry,
        string pluginPath,
        IReadOnlyList<string> probeDirectories,
        string packageDescription,
        NuGetPluginInstallResult? installResult)
    {
        var loadContext = new DynamicPluginLoadContext(pluginPath, probeDirectories);
        try
        {
            var assembly = loadContext.LoadFromAssemblyPath(pluginPath);
            var setupType = assembly.GetTypes()
                .FirstOrDefault(t => !t.IsAbstract
                                     && t.IsAssignableTo(typeof(IPluginSetupItem))
                                     && string.Equals(t.Name, entry.SetupItemName, StringComparison.Ordinal));

            if (setupType is null)
                throw new InvalidOperationException($"程序集 {pluginPath} 中未找到插件安装类 {entry.SetupItemName}。");

            // 静态插件描述符契约仍使用 PluginEntry 承载入口信息；包插件通过 PluginHandle.Package 暴露包配置
            var descriptorOptions = new PluginEntry
            {
                Enabled = true,
                PluginDirectory = Path.GetDirectoryName(pluginPath) ?? string.Empty,
                AssemblyFileName = Path.GetFileName(pluginPath),
                SetupItemName = entry.SetupItemName,
                DisplayName = entry.PackageId,
                Version = entry.PackageVersion,
                Description = packageDescription,
                PluginPath = pluginPath
            };
            var descriptor = new PluginSetupDescriptor(pluginPath, assembly, setupType, descriptorOptions);
            var setup = descriptor.Create()
                        ?? throw new InvalidOperationException($"无法创建插件安装类实例：{entry.SetupItemName}。");

            return new PluginAssemblyHandle(
                entry,
                pluginPath,
                packageDescription,
                loadContext,
                setup,
                descriptorOptions,
                installResult);
        }
        catch
        {
            loadContext.Unload();
            throw;
        }
    }
}

/// <summary>
/// 插件服务注册与配置注入的公共逻辑：调用 Install、构建合并配置并注册 IConfiguration/IPluginInfo。
/// </summary>
internal static class PluginSetupInstallation
{
    public static IConfiguration RegisterPlugin(
        IPluginSetupItem setup,
        PluginEntry descriptorOptions,
        IServiceCollection services,
        IConfiguration baseConfiguration)
    {
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(descriptorOptions);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(baseConfiguration);

        var configBuilder = new ConfigurationBuilder();
        var pluginBasePath = Path.GetDirectoryName(Path.GetFullPath(setup.PluginDescriptor.PluginFilePath));
        configBuilder.SetBasePath(pluginBasePath).AddConfiguration(baseConfiguration, true);
        setup.Install(services, configBuilder);

        var pluginConfiguration = configBuilder.Build();
        services.RemoveAll<IConfiguration>();
        services.AddSingleton<IConfiguration>(pluginConfiguration);
        services.TryAddSingleton<IPluginInfo>(descriptorOptions);
        return pluginConfiguration;
    }
}
