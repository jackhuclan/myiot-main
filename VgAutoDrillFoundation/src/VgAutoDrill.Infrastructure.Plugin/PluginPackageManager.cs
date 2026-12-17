using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Versioning;
using System.Reflection;
using System.Runtime.Loader;

namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// NuGet 包插件统一运行时：
/// 负责包源发现（Discover）、依赖解析/安装、加载、枚举、卸载与重载。
/// </summary>
internal sealed class PluginPackageManager : IPluginPackageManager
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<PluginPackageManager>? _logger;
    private readonly IServiceCollection? _hostServices;
    private readonly NuGetPluginInstaller _installer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, PluginHandle> _handles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DynamicPluginContext> _contexts = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _sync = new();
    private bool _disposed;

    public PluginPackageManager(
        IConfiguration configuration,
        ILogger<PluginPackageManager>? logger = null,
        IServiceCollection? hostServices = null)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger;
        _hostServices = hostServices;
        _installer = new NuGetPluginInstaller(new NuGetLoggerAdapter(logger));
    }

    public event Action<PluginPackageEntry>? Loading;

    public event Action<PluginPackageEntry>? Loaded;

    public event Action<PluginPackageEntry>? UnLoading;

    public event Action<PluginPackageEntry>? UnLoaded;

    public IReadOnlyCollection<PluginHandle> Plugins
    {
        get
        {
            lock (_sync)
            {
                return _handles.Values.ToList();
            }
        }
    }

    public PluginHandle? Find(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId)) return null;
        lock (_sync)
        {
            return _handles.TryGetValue(packageId, out var handle) ? handle : null;
        }
    }

    public PluginDiscoveryResult Discover(string packageSource)
    {
        ThrowIfDisposed();
        if (!Directory.Exists(packageSource))
            throw new DirectoryNotFoundException($"包源目录不存在：{packageSource}");

        var result = new PluginDiscoveryResult();
        var sourceDirectory = Path.GetFullPath(packageSource);
        var targetFramework = GetHostTargetFramework();

        // 第一遍只读 nuspec 元数据；后续按包 ID 分组、版本从高到低探测 lib 程序集
        var candidates = new List<PackageCandidate>();
        foreach (var nupkg in Directory.EnumerateFiles(sourceDirectory, "*.nupkg", SearchOption.TopDirectoryOnly))
        {
            try
            {
                using var reader = new PackageArchiveReader(nupkg);
                var description = reader.NuspecReader.GetDescription();
                candidates.Add(new PackageCandidate(
                    nupkg,
                    reader.GetIdentity(),
                    string.IsNullOrWhiteSpace(description) ? string.Empty : description));
            }
            catch (Exception ex)
            {
                result.Errors.Add($"跳过 {Path.GetFileName(nupkg)}：{ex.GetType().Name}: {ex.Message}");
            }
        }

        var seenPluginPackages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in candidates
                     .GroupBy(c => c.Identity.Id, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var candidate in group.OrderByDescending(c => c.Identity.Version, VersionComparer.VersionRelease))
            {
                ProbePackage(candidate, sourceDirectory, targetFramework, seenPluginPackages, result);
            }
        }

        return result;
    }

    public async Task<PluginHandle> LoadPackageAsync(PluginPackageEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            return await LoadPackageCoreAsync(entry, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyCollection<PluginHandle>> LoadConfiguredPackagesAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var options = _configuration.GetSection(nameof(PluginPackageOptions)).Get<PluginPackageOptions>();
        if (options is null || options.Count == 0)
            return Array.Empty<PluginHandle>();

        var loaded = new List<PluginHandle>();
        foreach (var entry in options.Where(x => x.Enabled))
        {
            bool alreadyLoaded;
            lock (_sync)
            {
                alreadyLoaded = _contexts.ContainsKey(entry.PackageId);
            }

            if (alreadyLoaded) continue;

            try
            {
                // 先尝试直接加载插件缓存中已解压的包；不可用或加载失败时回退到原有安装/解压加载流程
                var handle = await TryLoadCachedPackageAsync(entry, cancellationToken).ConfigureAwait(false)
                             ?? await LoadPackageAsync(entry, cancellationToken).ConfigureAwait(false);
                loaded.Add(handle);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 单个包插件加载失败不影响其它插件和宿主启动
                _logger?.LogError(ex, "加载 NuGet 包插件 {PluginName} 失败。", entry.SetupItemName);
            }
        }

        return loaded;
    }

    public async Task<bool> UnloadAsync(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId)) return false;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            lock (_sync)
            {
                if (!_contexts.ContainsKey(packageId)) return false;
            }

            await UnloadCoreAsync(packageId).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PluginHandle> ReloadPackageAsync(string packageId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            throw new ArgumentException("包 ID 不能为空。", nameof(packageId));

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();

            PluginPackageEntry packageEntry;
            lock (_sync)
            {
                if (!_handles.TryGetValue(packageId, out var oldHandle))
                    throw new InvalidOperationException($"插件包 {packageId} 尚未加载，无法重载。");
                packageEntry = oldHandle.Package;
            }

            await UnloadCoreAsync(packageId).ConfigureAwait(false);
            return await LoadPackageCoreAsync(packageEntry, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public T? GetService<T>(string packageId) where T : class
    {
        var handle = Find(packageId);
        return handle?.GetService<T>();
    }

    /// <summary>
    /// 尝试直接从插件包缓存中已解压的包加载插件（跳过依赖解析与解压安装）。
    /// 仅当条目已启用、缓存中存在目标框架兼容的已解压根包且入口程序集加载成功时返回句柄；
    /// 禁用、缓存不存在、缓存布局不完整或加载失败均返回 null，由调用方回退到 <see cref="LoadPackageAsync"/>。
    /// 失败路径不会注册句柄，已创建的加载上下文与插件容器会被释放。
    /// </summary>
    internal async Task<PluginHandle?> TryLoadCachedPackageAsync(
        PluginPackageEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!entry.Enabled) return null;
        // 强制重新安装：跳过缓存直接加载路径，交由 LoadPackageAsync 重新解压安装
        if (entry.ForceReinstall) return null;
        if (string.IsNullOrWhiteSpace(entry.SetupItemName) || string.IsNullOrWhiteSpace(entry.PackageId))
            return null;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            EnsureNotLoaded(entry);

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

            RaiseEvent(Loading, entry, nameof(Loading));
            try
            {
                return LoadPluginAssembly(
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
        finally
        {
            _gate.Release();
        }
    }

    private async Task<PluginHandle> LoadPackageCoreAsync(PluginPackageEntry entry, CancellationToken cancellationToken)
    {
        ValidateEntry(entry);
        EnsureNotLoaded(entry);

        RaiseEvent(Loading, entry, nameof(Loading));

        var packageCache = NuGetPluginInstaller.ResolvePackageCache(entry);
        var targetFramework = NuGetPluginInstaller.ResolveTargetFramework(entry.TargetFramework);
        var installResult = await _installer
            .InstallAsync(entry, packageCache, targetFramework, cancellationToken)
            .ConfigureAwait(false);

        return LoadPluginAssembly(
            entry,
            installResult.EntryAssemblyPath,
            installResult.ProbeDirectories,
            entry.PackageDescription,
            installResult);
    }

    private static void ValidateEntry(PluginPackageEntry entry)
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

    private void EnsureNotLoaded(PluginPackageEntry entry)
    {
        lock (_sync)
        {
            if (_contexts.ContainsKey(entry.PackageId))
                throw new InvalidOperationException($"插件包 {entry.PackageId} 已加载，请先卸载或使用 ReloadPackageAsync。");
        }
    }

    /// <summary>
    /// 共享的插件程序集加载与注册流程：创建可回收加载上下文、定位安装类、构建独立容器并触发 OnLoaded，
    /// 全部成功后才注册句柄并触发 Loaded；任一环节失败都会回滚容器、卸载加载上下文且不注册句柄。
    /// </summary>
    private PluginHandle LoadPluginAssembly(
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
                LoadMode = PluginLoadMode.Dynamic,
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

            // 复用宿主容器且宿主已提供服务集合时复用宿主集合；否则为插件创建独立服务集合
            var useHostServices = entry.ReuseHostContainer && _hostServices is not null;
            var services = useHostServices ? _hostServices! : new ServiceCollection();
            var configBuilder = new ConfigurationBuilder();
            configBuilder.AddConfiguration(_configuration, true);

            setup.Install(services, configBuilder);

            var pluginConfiguration = configBuilder.Build();
            if (useHostServices)
            {
                services.RemoveAll<IConfiguration>();
                services.AddSingleton<IConfiguration>(pluginConfiguration);
            }
            else
            {
                services.TryAddSingleton<IConfiguration>(pluginConfiguration);
            }
            services.TryAddSingleton<IPluginInfo>(descriptorOptions);

            var provider = services.BuildServiceProvider();
            try
            {
                if (setup is IDynamicPluginSetup dynamicSetup)
                    dynamicSetup.OnLoaded(provider);
            }
            catch (Exception ex)
            {
                // OnLoaded 失败时尽力回滚：先通知插件清理已创建的外部资源（异常隔离，不覆盖原始异常），
                // 再释放插件独立容器，最后由外层 catch 卸载可回收加载上下文。
                if (setup is IDynamicPluginSetup dynamicSetup)
                {
                    try
                    {
                        dynamicSetup.OnUnloading();
                    }
                    catch (Exception rollbackEx)
                    {
                        _logger?.LogError(rollbackEx, "回滚插件 {PluginName} 的 OnLoaded 失败时，OnUnloading 抛出异常。", entry.SetupItemName);
                    }
                }

                provider.Dispose();
                _logger?.LogError(ex, "插件 {PluginName} 的 OnLoaded 回调失败，已回滚加载。", entry.SetupItemName);
                throw;
            }

            var context = new DynamicPluginContext(pluginPath, setup, provider, loadContext);
            entry.PackagePath = pluginPath;
            entry.PackageDescription = packageDescription;
            var handle = new PluginHandle(entry)
            {
                IsLoaded = true,
                Services = provider
            };

            lock (_sync)
            {
                _contexts[entry.PackageId] = context;
                _handles[entry.PackageId] = handle;
            }

            if (installResult is not null)
            {
                _logger?.LogInformation(
                    "已加载 NuGet 包插件 {PluginName}（{PackageId} {PackageVersion}，共安装 {PackageCount} 个包）。",
                    entry.SetupItemName,
                    installResult.RootPackage.Id,
                    installResult.RootPackage.Version.ToNormalizedString(),
                    installResult.Packages.Count);
            }
            else
            {
                _logger?.LogInformation(
                    "已从插件包缓存加载 NuGet 包插件 {PluginName}（{PackageId} {PackageVersion}）。",
                    entry.SetupItemName,
                    entry.PackageId,
                    entry.PackageVersion);
            }

            RaiseEvent(Loaded, entry, nameof(Loaded));
            return handle;
        }
        catch
        {
            loadContext.Unload();
            throw;
        }
    }

    private async Task UnloadCoreAsync(string packageId)
    {
        DynamicPluginContext? context;
        PluginHandle? handle;
        lock (_sync)
        {
            if (!_contexts.TryGetValue(packageId, out context))
                return;

            _handles.TryGetValue(packageId, out handle);
        }

        var entry = handle?.Package;
        if (entry is not null)
            RaiseEvent(UnLoading, entry, nameof(UnLoading));

        lock (_sync)
        {
            _contexts.Remove(packageId);
            if (handle is not null)
            {
                handle.IsLoaded = false;
                handle.Services = null;
                _handles.Remove(packageId);
            }
        }

        try
        {
            await context.DisposeAsync().ConfigureAwait(false);
            _logger?.LogInformation("已动态卸载插件 {PluginName}。", packageId);
        }
        catch (Exception ex)
        {
            // 卸载尽力而为：回调或容器释放异常不阻止句柄回收
            _logger?.LogError(ex, "动态卸载插件 {PluginName} 时发生异常。", packageId);
        }
        finally
        {
            if (entry is not null)
                RaiseEvent(UnLoaded, entry, nameof(UnLoaded));
        }
    }

    private void RaiseEvent(Action<PluginPackageEntry>? handlers, PluginPackageEntry entry, string eventName)
    {
        if (handlers is null) return;

        foreach (var callback in handlers.GetInvocationList())
        {
            try
            {
                ((Action<PluginPackageEntry>)callback)(entry);
            }
            catch (Exception ex)
            {
                // 事件订阅者异常隔离，避免影响插件加载/卸载主流程
                _logger?.LogError(ex, "插件包事件 {EventName} 的订阅者抛出异常（{PluginName}）。", eventName, entry.SetupItemName);
            }
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PluginPackageManager));
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            List<string> packageIds;
            lock (_sync)
            {
                packageIds = _contexts.Keys.ToList();
            }

            foreach (var packageId in packageIds)
            {
                await UnloadCoreAsync(packageId).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    #region 包源发现

    private static void ProbePackage(
        PackageCandidate candidate,
        string sourceDirectory,
        NuGetFramework targetFramework,
        Dictionary<string, string> seenPluginPackages,
        PluginDiscoveryResult result)
    {
        var packagePath = candidate.Path;
        var packageFileName = Path.GetFileName(packagePath);
        try
        {
            using var reader = new PackageArchiveReader(packagePath);
            var libGroups = reader.GetLibItems().ToList();
            if (libGroups.Count == 0) return;

            var nearestFramework = new FrameworkReducer()
                .GetNearest(targetFramework, libGroups.Select(g => g.TargetFramework));
            if (nearestFramework is null)
            {
                // 仅当包内确实有 lib 资产但都不兼容目标框架时提示，普通依赖/内容包没有 lib 时静默跳过
                result.Errors.Add($"跳过 {packageFileName}：不包含与 {targetFramework.GetShortFolderName()} 兼容的 lib 资产");
                return;
            }

            var libGroup = libGroups.First(g => g.TargetFramework.Equals(nearestFramework));
            var dlls = libGroup.Items
                .Where(IsManagedAssemblyFile)
                .OrderBy(item => IsEntryAssemblyName(item, candidate.Identity.Id) ? 0 : 1)
                .ThenBy(item => item, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (dlls.Count == 0) return;

            foreach (var dll in dlls)
            {
                var context = new ProbeLoadContext();
                try
                {
                    // ALC.LoadFromStream 需要可定位流，zip 条目流需先复制到内存
                    using var entryStream = reader.GetStream(dll);
                    using var assemblyStream = new MemoryStream();
                    entryStream.CopyTo(assemblyStream);
                    assemblyStream.Position = 0;
                    var assembly = context.LoadFromStream(assemblyStream);
                    foreach (var type in GetLoadableTypes(assembly))
                    {
                        if (type.IsAbstract || !type.IsAssignableTo(typeof(IPluginSetupItem))) continue;

                        var pluginName = type.Name;
                        if (seenPluginPackages.TryGetValue(pluginName, out var existingPackageId))
                        {
                            // 同一包的不同版本：保留先探测到的高版本，静默跳过低版本；
                            // 不同包声明同名插件：记录错误，提示冲突
                            if (!string.Equals(existingPackageId, candidate.Identity.Id, StringComparison.OrdinalIgnoreCase))
                            {
                                result.Errors.Add(
                                    $"发现重复插件名 {pluginName}（{existingPackageId} 与 {candidate.Identity.Id}），已忽略：{packageFileName}");
                            }

                            continue;
                        }

                        seenPluginPackages[pluginName] = candidate.Identity.Id;
                        result.Plugins.Add(new PluginPackageEntry
                        {
                            SetupItemName = pluginName,
                            PackageId = candidate.Identity.Id,
                            PackageVersion = candidate.Identity.Version.ToNormalizedString(),
                            PackageSource = sourceDirectory,
                            PackagePath = packagePath,
                            EntryAssembly = Path.GetFileName(dll),
                            PackageDescription = candidate.PackageDescription,
                            PackageName = packageFileName,
                            Enabled = true
                        });
                    }
                }
                catch (Exception ex)
                {
                    // 包内非入口依赖 DLL 读取失败属于正常情况；仅入口程序集失败时提示
                    if (IsEntryAssemblyName(dll, candidate.Identity.Id))
                    {
                        result.Errors.Add($"跳过 {packageFileName}/{Path.GetFileName(dll)}：{ex.GetType().Name}: {ex.Message}");
                    }
                }
                finally
                {
                    context.Unload();
                }
            }
        }
        catch (Exception ex)
        {
            result.Errors.Add($"跳过 {packageFileName}：{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static NuGetFramework GetHostTargetFramework()
    {
        return new NuGetFramework(
            FrameworkConstants.FrameworkIdentifiers.NetCoreApp,
            new Version(Environment.Version.Major, 0, 0, 0));
    }

    private static bool IsManagedAssemblyFile(string path)
    {
        return path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
               && !path.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsEntryAssemblyName(string item, string packageId)
    {
        return string.Equals(Path.GetFileNameWithoutExtension(item), packageId, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(type => type is not null)!;
        }
    }

    private sealed class PackageCandidate
    {
        public PackageCandidate(string path, PackageIdentity identity, string packageDescription)
        {
            Path = path;
            Identity = identity;
            PackageDescription = packageDescription;
        }

        public string Path { get; }

        public PackageIdentity Identity { get; }

        public string PackageDescription { get; }
    }

    /// <summary>
    /// 仅用于读取元数据的可回收加载上下文：契约等宿主已有程序集回落默认上下文。
    /// </summary>
    private sealed class ProbeLoadContext : AssemblyLoadContext
    {
        public ProbeLoadContext()
            : base($"Probe:Package:{Guid.NewGuid():N}", isCollectible: true)
        {
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            try
            {
                return Default.LoadFromAssemblyName(assemblyName);
            }
            catch (FileNotFoundException)
            {
            }
            catch (FileLoadException)
            {
            }
            catch (BadImageFormatException)
            {
            }

            return null;
        }
    }

    #endregion
}
