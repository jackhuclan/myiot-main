using NuGet.Configuration;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Resolver;
using NuGet.Versioning;

namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 一次包插件安装结果：安装的包集合（依赖优先）、入口程序集路径与私有程序集探测目录。
/// </summary>
internal sealed class NuGetPluginInstallResult
{
    public NuGetPluginInstallResult(
        PackageIdentity rootPackage,
        IReadOnlyList<PackageIdentity> packages,
        string entryAssemblyPath,
        IReadOnlyList<string> probeDirectories)
    {
        RootPackage = rootPackage;
        Packages = packages;
        EntryAssemblyPath = entryAssemblyPath;
        ProbeDirectories = probeDirectories;
    }

    public PackageIdentity RootPackage { get; }

    /// <summary>
    /// 已安装的完整闭包，按“依赖在前、根包在后”的拓扑顺序排列。
    /// </summary>
    public IReadOnlyList<PackageIdentity> Packages { get; }

    public string EntryAssemblyPath { get; }

    /// <summary>
    /// 插件私有程序集探测目录：入口程序集所在目录优先，其后是各依赖包最近的 lib/{tfm} 目录。
    /// </summary>
    public IReadOnlyList<string> ProbeDirectories { get; }
}

/// <summary>
/// 已解压插件包在插件缓存中的布局：入口程序集路径、程序集探测目录与包描述。
/// </summary>
internal sealed class NuGetPluginCacheLayout
{
    public NuGetPluginCacheLayout(
        string entryAssemblyPath,
        IReadOnlyList<string> probeDirectories,
        string packageDescription)
    {
        EntryAssemblyPath = entryAssemblyPath;
        ProbeDirectories = probeDirectories;
        PackageDescription = packageDescription;
    }

    public string EntryAssemblyPath { get; }

    public IReadOnlyList<string> ProbeDirectories { get; }

    public string PackageDescription { get; }
}

/// <summary>
/// 方案 A 的 NuGet 侧实现：
/// 1) 以本地 .nupkg 文件夹为源读取 nuspec/依赖组（不解压）；
/// 2) 用 NuGet.Resolver 解析出目标框架下的依赖闭包（根包版本精确锁定）；
/// 3) 用 PackageExtractor.InstallFromSourceAsync 按全局包目录布局安装到独立包缓存目录；
/// 4) 读取已安装包最近 lib/{tfm}，定位入口程序集与依赖探测目录。
/// </summary>
internal sealed class NuGetPluginInstaller
{
    private readonly NuGet.Common.ILogger _logger;

    public NuGetPluginInstaller(NuGet.Common.ILogger logger)
    {
        _logger = logger ?? new NuGetLoggerAdapter(null);
    }

    public async Task<NuGetPluginInstallResult> InstallAsync(
        PluginPackageEntry entry,
        string packageCache,
        NuGetFramework targetFramework,
        CancellationToken cancellationToken)
    {
        ValidateEntry(entry);

        var sourceRoot = ResolveSourceRoot(entry.PackageSource);
        var versionFolderResolver = new VersionFolderPathResolver(packageCache);

        using var cacheContext = new SourceCacheContext();
        var repository = Repository.Factory.GetCoreV3(sourceRoot);
        var dependencyInfoResource = await repository.GetResourceAsync<DependencyInfoResource>(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"无法为本地包源 {sourceRoot} 创建依赖信息服务。");

        // 1. 仅读取 nuspec 收集与根包可达的所有包（按目标框架选依赖组）
        var availablePackages = await CollectAvailablePackagesAsync(
            dependencyInfoResource,
            entry.PackageId,
            targetFramework,
            cacheContext,
            cancellationToken).ConfigureAwait(false);

        // 2. 锁定根包版本，解析依赖闭包
        var pinnedPackages = PinRootPackage(availablePackages, entry, sourceRoot, out var rootVersion);
        var resolvedPackages = ResolveClosure(entry.PackageId, rootVersion, pinnedPackages, cancellationToken);
        var orderedPackages = OrderDependenciesFirst(resolvedPackages, pinnedPackages);

        // 3. 逐个按全局包目录布局安装（幂等：已存在 .nupkg.metadata 则跳过）
        var rootIdentity = new PackageIdentity(entry.PackageId, rootVersion);
        string? rootNupkgPath = null;
        foreach (var identity in orderedPackages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var nupkgPath = FindNupkgPath(sourceRoot, identity, cancellationToken);
            if (string.Equals(identity.Id, rootIdentity.Id, StringComparison.OrdinalIgnoreCase)
                && VersionComparer.VersionRelease.Equals(identity.Version, rootIdentity.Version))
            {
                rootNupkgPath = nupkgPath;
            }

            await EnsureInstalledAsync(
                packageCache,
                versionFolderResolver,
                identity,
                nupkgPath,
                sourceRoot,
                entry.ForceReinstall,
                cancellationToken).ConfigureAwait(false);
        }

        // 4. 从已安装目录选择 lib 资产，定位入口程序集与探测目录
        var layout = PlanLayout(versionFolderResolver, orderedPackages, rootIdentity, entry.EntryAssembly, targetFramework);

        entry.PackageDescription = ReadPackageDescription(rootNupkgPath);

        return new NuGetPluginInstallResult(rootIdentity, orderedPackages, layout.EntryAssemblyPath, layout.ProbeDirectories);
    }

    /// <summary>
    /// 尝试从 plugins-cache 已解压的包布局解析缓存加载所需的入口程序集、探测目录与描述。
    /// 仅当根包在缓存中存在、包含目标框架兼容的 lib 程序集且能确定入口程序集时返回 true；
    /// 任一条件不满足返回 false，由调用方回退到完整安装流程。本方法不修改包缓存。
    /// </summary>
    internal bool TryResolveCachedLayout(
        PluginPackageEntry entry,
        string packageCache,
        NuGetFramework targetFramework,
        out NuGetPluginCacheLayout? layout)
    {
        layout = null;
        if (string.IsNullOrWhiteSpace(entry.PackageId)) return false;
        // 强制重新安装时不得复用缓存布局，交由完整安装流程重新解压
        if (entry.ForceReinstall) return false;

        var rootVersion = ResolveCachedRootVersion(entry, packageCache);
        if (rootVersion is null) return false;

        var versionFolderResolver = new VersionFolderPathResolver(packageCache);
        var rootIdentity = new PackageIdentity(entry.PackageId, rootVersion);
        var rootInstallPath = versionFolderResolver.GetInstallPath(rootIdentity.Id, rootIdentity.Version);
        if (!Directory.Exists(rootInstallPath)) return false;

        var frameworkReducer = new FrameworkReducer();
        if (!TryGetCachedLibDlls(rootInstallPath, targetFramework, frameworkReducer, out var rootDlls))
            return false;

        string entryAssemblyPath;
        try
        {
            entryAssemblyPath = SelectEntryAssembly(entry.EntryAssembly, rootDlls, rootIdentity.Id);
        }
        catch (InvalidOperationException)
        {
            // 缓存布局无法唯一定位入口程序集时不视作可用缓存，交由完整安装流程重新校验
            return false;
        }

        var probeDirectories = new List<string>();
        AddProbeDirectoriesFromDlls(rootDlls, probeDirectories);
        AddCachedDependencyProbeDirectories(
            rootInstallPath,
            rootIdentity.Id,
            packageCache,
            targetFramework,
            frameworkReducer,
            probeDirectories);

        // 入口程序集目录始终优先探测，其后是依赖包的 lib 目录
        var entryDirectory = Path.GetDirectoryName(entryAssemblyPath)!;
        probeDirectories.RemoveAll(d => string.Equals(d, entryDirectory, StringComparison.OrdinalIgnoreCase));
        probeDirectories.Insert(0, entryDirectory);

        var description = ReadPackageDescription(
            versionFolderResolver.GetPackageFilePath(rootIdentity.Id, rootIdentity.Version));
        layout = new NuGetPluginCacheLayout(entryAssemblyPath, probeDirectories, description);
        return true;
    }

    private static NuGetVersion? ResolveCachedRootVersion(PluginPackageEntry entry, string packageCache)
    {
        if (!string.IsNullOrWhiteSpace(entry.PackageVersion))
            return NuGetVersion.TryParse(entry.PackageVersion.Trim(), out var requested) ? requested : null;

        var packageDirectory = Path.Combine(packageCache, entry.PackageId.ToLowerInvariant());
        if (!Directory.Exists(packageDirectory)) return null;

        var versions = new List<NuGetVersion>();
        foreach (var versionDirectory in Directory.EnumerateDirectories(packageDirectory))
        {
            if (NuGetVersion.TryParse(Path.GetFileName(versionDirectory), out var version))
                versions.Add(version);
        }

        if (versions.Count == 0) return null;

        // 与安装流程一致：优先最高稳定版，无稳定版时取最高预发布版
        return versions
                   .Where(v => !v.IsPrerelease)
                   .OrderByDescending(v => v, VersionComparer.VersionRelease)
                   .FirstOrDefault()
               ?? versions
                   .OrderByDescending(v => v, VersionComparer.VersionRelease)
                   .First();
    }

    private static bool TryGetCachedLibDlls(
        string installPath,
        NuGetFramework targetFramework,
        FrameworkReducer frameworkReducer,
        out List<string> dlls)
    {
        dlls = new List<string>();
        try
        {
            using var folderReader = new PackageFolderReader(installPath);
            var libGroups = folderReader.GetLibItems().ToList();
            if (libGroups.Count == 0) return false;

            var nearestFramework = frameworkReducer.GetNearest(targetFramework, libGroups.Select(g => g.TargetFramework));
            if (nearestFramework is null) return false;

            var libGroup = libGroups.First(g => g.TargetFramework.Equals(nearestFramework));
            dlls = libGroup.Items
                .Where(IsManagedAssemblyFile)
                .Select(item => Path.GetFullPath(Path.Combine(installPath, item.Replace('/', Path.DirectorySeparatorChar))))
                .Where(File.Exists)
                .ToList();
            return dlls.Count > 0;
        }
        catch
        {
            // 缓存目录损坏或包元数据不可读时视为缓存不可用
            return false;
        }
    }

    private static void AddProbeDirectoriesFromDlls(IEnumerable<string> dlls, List<string> probeDirectories)
    {
        foreach (var directory in dlls.Select(d => Path.GetDirectoryName(d)!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!probeDirectories.Contains(directory, StringComparer.OrdinalIgnoreCase))
                probeDirectories.Add(directory);
        }
    }

    private static void AddCachedDependencyProbeDirectories(
        string rootInstallPath,
        string rootPackageId,
        string packageCache,
        NuGetFramework targetFramework,
        FrameworkReducer frameworkReducer,
        List<string> probeDirectories)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rootPackageId };
        var pending = new Queue<string>();
        pending.Enqueue(rootInstallPath);

        var versionFolderResolver = new VersionFolderPathResolver(packageCache);
        while (pending.Count > 0)
        {
            var installPath = pending.Dequeue();
            foreach (var dependency in ReadCachedDependencies(installPath, targetFramework, frameworkReducer))
            {
                if (!visited.Add(dependency.Id)) continue;

                var dependencyVersion = ResolveCachedDependencyVersion(packageCache, dependency.Id, dependency.VersionRange);
                if (dependencyVersion is null) continue;

                var dependencyInstallPath = versionFolderResolver.GetInstallPath(dependency.Id, dependencyVersion);
                if (!Directory.Exists(dependencyInstallPath)) continue;

                if (TryGetCachedLibDlls(dependencyInstallPath, targetFramework, frameworkReducer, out var dlls))
                    AddProbeDirectoriesFromDlls(dlls, probeDirectories);

                pending.Enqueue(dependencyInstallPath);
            }
        }
    }

    private static IReadOnlyList<PackageDependency> ReadCachedDependencies(
        string installPath,
        NuGetFramework targetFramework,
        FrameworkReducer frameworkReducer)
    {
        try
        {
            using var folderReader = new PackageFolderReader(installPath);
            using var nuspecStream = folderReader.GetNuspec();
            var nuspecReader = new NuspecReader(nuspecStream);
            var groups = nuspecReader.GetDependencyGroups().ToList();
            if (groups.Count == 0) return Array.Empty<PackageDependency>();

            var nearestFramework = frameworkReducer.GetNearest(targetFramework, groups.Select(g => g.TargetFramework));
            if (nearestFramework is null) return Array.Empty<PackageDependency>();

            var group = groups.FirstOrDefault(g => g.TargetFramework.Equals(nearestFramework));
            return group?.Packages.ToList() ?? (IReadOnlyList<PackageDependency>)Array.Empty<PackageDependency>();
        }
        catch
        {
            // 依赖元数据不可读不影响入口程序集加载，仅缺少对应探测目录
            return Array.Empty<PackageDependency>();
        }
    }

    private static NuGetVersion? ResolveCachedDependencyVersion(
        string packageCache,
        string dependencyId,
        VersionRange? versionRange)
    {
        var packageDirectory = Path.Combine(packageCache, dependencyId.ToLowerInvariant());
        if (!Directory.Exists(packageDirectory)) return null;

        var candidates = new List<NuGetVersion>();
        foreach (var versionDirectory in Directory.EnumerateDirectories(packageDirectory))
        {
            if (!NuGetVersion.TryParse(Path.GetFileName(versionDirectory), out var version)) continue;
            if (versionRange is not null && !versionRange.Satisfies(version)) continue;
            candidates.Add(version);
        }

        // 与依赖解析默认的 Lowest 行为一致，优先最低满足版本，使探测目录与安装布局一致
        return candidates
            .OrderBy(v => v, VersionComparer.VersionRelease)
            .FirstOrDefault();
    }

    private string ReadPackageDescription(string? nupkgPath)
    {
        if (string.IsNullOrEmpty(nupkgPath) || !File.Exists(nupkgPath)) return string.Empty;

        try
        {
            using var reader = new PackageArchiveReader(nupkgPath);
            var description = reader.NuspecReader.GetDescription();
            return string.IsNullOrWhiteSpace(description) ? string.Empty : description;
        }
        catch (Exception ex)
        {
            // 描述仅用于展示，读取失败不应影响包安装与现有属性解析
            _logger.LogWarning($"读取包 {Path.GetFileName(nupkgPath)} 的 nuspec description 失败：{ex.Message}");
            return string.Empty;
        }
    }

    internal static string ResolvePackageCache(PluginPackageEntry entry)
    {
        var root = string.IsNullOrWhiteSpace(entry.PackageCache)
            ? Path.Combine(AppContext.BaseDirectory, "plugins-cache")
            : entry.PackageCache.Trim();

        if (!Path.IsPathRooted(root))
            root = Path.Combine(AppContext.BaseDirectory, root);

        return Path.GetFullPath(root);
    }

    internal static NuGetFramework ResolveTargetFramework(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var framework = NuGetFramework.ParseFolder(configured.Trim());
            if (framework.IsUnsupported)
                throw new InvalidOperationException($"无法识别的 TargetFramework：{configured}");
            return framework;
        }

        // 按宿主实际运行的 .NET 主版本选择 net{主版本}.0
        return new NuGetFramework(
            FrameworkConstants.FrameworkIdentifiers.NetCoreApp,
            new Version(Environment.Version.Major, 0, 0, 0));
    }

    private static void ValidateEntry(PluginPackageEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.SetupItemName))
            throw new ArgumentException("SetupItemName 不能为空。", nameof(entry));
        if (string.IsNullOrWhiteSpace(entry.PackageId))
            throw new ArgumentException("PackageId 不能为空。", nameof(entry));
        if (string.IsNullOrWhiteSpace(entry.PackageSource))
            throw new ArgumentException("PackageSource 不能为空。", nameof(entry));
        ValidatePackageVersion(entry);
    }

    /// <summary>
    /// 校验可选的 PackageVersion：空值/空白表示自动选择版本；非空白时必须能解析为合法 NuGet 版本。
    /// </summary>
    internal static void ValidatePackageVersion(PluginPackageEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.PackageVersion)) return;
        if (NuGetVersion.TryParse(entry.PackageVersion.Trim(), out _)) return;

        throw new InvalidOperationException(
            $"插件 {entry.SetupItemName} 的 PackageVersion 不是有效的 NuGet 版本：{entry.PackageVersion}");
    }

    private static string ResolveSourceRoot(string packageSource)
    {
        var path = packageSource.Trim();
        if (!Path.IsPathRooted(path))
            path = Path.Combine(AppContext.BaseDirectory, path);
        path = Path.GetFullPath(path);

        if (File.Exists(path))
        {
            if (!path.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"PackageSource 指向的文件不是 .nupkg：{path}");
            return Path.GetDirectoryName(path)!;
        }

        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException($"未找到本地包源：{path}");

        return path;
    }

    private async Task<List<SourcePackageDependencyInfo>> CollectAvailablePackagesAsync(
        DependencyInfoResource dependencyInfoResource,
        string rootPackageId,
        NuGetFramework targetFramework,
        SourceCacheContext cacheContext,
        CancellationToken cancellationToken)
    {
        var allPackages = new List<SourcePackageDependencyInfo>();
        var visitedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pendingIds = new Queue<string>();
        pendingIds.Enqueue(rootPackageId);

        while (pendingIds.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var packageId = pendingIds.Dequeue();
            if (!visitedIds.Add(packageId)) continue;

            var packages = (await dependencyInfoResource
                    .ResolvePackages(packageId, targetFramework, cacheContext, _logger, cancellationToken)
                    .ConfigureAwait(false))
                .Where(p => string.Equals(p.Id, packageId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            allPackages.AddRange(packages);

            foreach (var dependencyId in packages
                         .SelectMany(p => p.Dependencies ?? Enumerable.Empty<PackageDependency>())
                         .Select(d => d.Id)
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!visitedIds.Contains(dependencyId))
                    pendingIds.Enqueue(dependencyId);
            }
        }

        // 同一 id+version 只保留一条（多源/重复 nupkg 场景）
        return allPackages
            .GroupBy(p => (Id: p.Id.ToLowerInvariant(), Version: p.Version.ToNormalizedString()))
            .Select(g => g.First())
            .ToList();
    }

    private static List<SourcePackageDependencyInfo> PinRootPackage(
        List<SourcePackageDependencyInfo> availablePackages,
        PluginPackageEntry entry,
        string sourceRoot,
        out NuGetVersion rootVersion)
    {
        var rootCandidates = availablePackages
            .Where(p => string.Equals(p.Id, entry.PackageId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (rootCandidates.Count == 0)
            throw new InvalidOperationException($"本地包源 {sourceRoot} 中未找到包 {entry.PackageId}。");

        if (!string.IsNullOrWhiteSpace(entry.PackageVersion))
        {
            if (!NuGetVersion.TryParse(entry.PackageVersion.Trim(), out var requested))
                throw new InvalidOperationException(
                    $"插件 {entry.SetupItemName} 的 PackageVersion 不是有效的 NuGet 版本：{entry.PackageVersion}");

            var matched = rootCandidates.FirstOrDefault(p => VersionComparer.VersionRelease.Equals(p.Version, requested));
            if (matched is null)
            {
                throw new InvalidOperationException(
                    $"本地包源 {sourceRoot} 中未找到包 {entry.PackageId} {entry.PackageVersion}。" +
                    $"已发现版本：{string.Join(", ", rootCandidates.Select(p => p.Version.ToNormalizedString()))}");
            }

            rootVersion = matched.Version;
        }
        else
        {
            var chosen = rootCandidates
                             .Where(p => !p.Version.IsPrerelease)
                             .OrderByDescending(p => p.Version, VersionComparer.VersionRelease)
                             .FirstOrDefault()
                         ?? rootCandidates
                             .OrderByDescending(p => p.Version, VersionComparer.VersionRelease)
                             .First();

            rootVersion = chosen.Version;
        }

        // 根包只保留锁定版本，确保解析器严格命中请求的版本
        var selectedVersion = rootVersion;
        return availablePackages
            .Where(p => !string.Equals(p.Id, entry.PackageId, StringComparison.OrdinalIgnoreCase)
                        || VersionComparer.VersionRelease.Equals(p.Version, selectedVersion))
            .ToList();
    }

    private List<PackageIdentity> ResolveClosure(
        string rootPackageId,
        NuGetVersion rootVersion,
        List<SourcePackageDependencyInfo> availablePackages,
        CancellationToken cancellationToken)
    {
        var context = new PackageResolverContext(
            DependencyBehavior.Lowest,
            new[] { rootPackageId },
            Array.Empty<string>(),
            Array.Empty<PackageReference>(),
            new[] { new PackageIdentity(rootPackageId, rootVersion) },
            availablePackages,
            Array.Empty<PackageSource>(),
            _logger);

        List<PackageIdentity> resolved;
        try
        {
            resolved = new PackageResolver()
                .Resolve(context, cancellationToken)
                .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        }
        catch (Exception ex) when (ex is NuGetResolverInputException or NuGetResolverConstraintException)
        {
            throw new InvalidOperationException(
                $"无法解析插件包 {rootPackageId} {rootVersion.ToNormalizedString()} 的依赖闭包：{ex.Message}", ex);
        }

        var resolvedRoot = resolved.FirstOrDefault(p => string.Equals(p.Id, rootPackageId, StringComparison.OrdinalIgnoreCase));
        if (resolvedRoot is null || !VersionComparer.VersionRelease.Equals(resolvedRoot.Version, rootVersion))
        {
            throw new InvalidOperationException(
                $"依赖解析结果未包含指定版本的根包 {rootPackageId} {rootVersion.ToNormalizedString()}。");
        }

        return resolved;
    }

    private static List<PackageIdentity> OrderDependenciesFirst(
        List<PackageIdentity> resolvedPackages,
        List<SourcePackageDependencyInfo> availablePackages)
    {
        var chosenById = resolvedPackages
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var infoByKey = availablePackages
            .GroupBy(p => (Id: p.Id.ToLowerInvariant(), Version: p.Version.ToNormalizedString()))
            .ToDictionary(g => g.Key, g => g.First());

        var ordered = new List<PackageIdentity>();
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(string packageId)
        {
            if (visited.Contains(packageId) || !chosenById.TryGetValue(packageId, out var identity))
                return;
            if (!visiting.Add(packageId))
                return; // 容忍异常依赖环，避免无限递归

            if (infoByKey.TryGetValue((identity.Id.ToLowerInvariant(), identity.Version.ToNormalizedString()), out var info))
            {
                foreach (var dependencyId in (info.Dependencies ?? Enumerable.Empty<PackageDependency>())
                             .Select(d => d.Id)
                             .Where(chosenById.ContainsKey))
                {
                    Visit(dependencyId);
                }
            }

            visiting.Remove(packageId);
            if (visited.Add(packageId))
                ordered.Add(identity);
        }

        foreach (var packageId in chosenById.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            Visit(packageId);

        return ordered;
    }

    private string FindNupkgPath(string sourceRoot, PackageIdentity identity, CancellationToken cancellationToken)
    {
        var package = LocalFolderUtility.GetPackageV2(sourceRoot, identity, _logger, cancellationToken);
        if (package is null || string.IsNullOrEmpty(package.Path) || !File.Exists(package.Path))
        {
            throw new InvalidOperationException(
                $"本地包源 {sourceRoot} 中未找到 {identity.Id} {identity.Version.ToNormalizedString()} 对应的 .nupkg 文件。");
        }

        return package.Path;
    }

    private async Task EnsureInstalledAsync(
        string packageCache,
        VersionFolderPathResolver versionFolderResolver,
        PackageIdentity identity,
        string nupkgPath,
        string sourceRoot,
        bool forceReinstall,
        CancellationToken cancellationToken)
    {
        var metadataPath = versionFolderResolver.GetNupkgMetadataPath(identity.Id, identity.Version);
        if (forceReinstall)
        {
            // 强制重装：清除已安装目录与元数据，确保后续完整重新解压
            var installPath = versionFolderResolver.GetInstallPath(identity.Id, identity.Version);
            if (Directory.Exists(installPath))
                Directory.Delete(installPath, recursive: true);
            if (File.Exists(metadataPath))
                File.Delete(metadataPath);
        }
        else if (File.Exists(metadataPath))
        {
            return;
        }

        _logger.LogInformation($"安装插件包 {identity.Id} {identity.Version.ToNormalizedString()} 到 {packageCache}");

        using var downloader = new NuGet.Protocol.LocalPackageArchiveDownloader(sourceRoot, nupkgPath, identity, _logger);
        var extractionContext = new PackageExtractionContext(
            packageSaveMode: PackageSaveMode.Defaultv3,
            xmlDocFileSaveMode: XmlDocFileSaveMode.Skip,
            clientPolicyContext: null,
            logger: _logger);

        var installed = await PackageExtractor
            .InstallFromSourceAsync(identity, downloader, versionFolderResolver, extractionContext, cancellationToken)
            .ConfigureAwait(false);

        if (!installed && !File.Exists(metadataPath))
        {
            throw new InvalidOperationException(
                $"安装插件包 {identity.Id} {identity.Version.ToNormalizedString()} 到 {packageCache} 失败。");
        }
    }

    private static PluginLayout PlanLayout(
        VersionFolderPathResolver versionFolderResolver,
        IReadOnlyList<PackageIdentity> orderedPackages,
        PackageIdentity rootIdentity,
        string? configuredEntryAssembly,
        NuGetFramework targetFramework)
    {
        var frameworkReducer = new FrameworkReducer();
        var probeDirectories = new List<string>();
        string? entryAssemblyPath = null;

        foreach (var identity in orderedPackages)
        {
            var installPath = versionFolderResolver.GetInstallPath(identity.Id, identity.Version);
            using var folderReader = new PackageFolderReader(installPath);
            var libGroups = folderReader.GetLibItems().ToList();
            var nearestFramework = libGroups.Count == 0
                ? null
                : frameworkReducer.GetNearest(targetFramework, libGroups.Select(g => g.TargetFramework));

            if (nearestFramework is null)
            {
                if (string.Equals(identity.Id, rootIdentity.Id, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"插件包 {identity.Id} {identity.Version.ToNormalizedString()} 不包含与目标框架 " +
                        $"{targetFramework.GetShortFolderName()} 兼容的 lib 资产。");
                }

                // 元包/纯配置包等没有 lib 资产的依赖允许跳过
                continue;
            }

            var libGroup = libGroups.First(g => g.TargetFramework.Equals(nearestFramework));
            var dlls = libGroup.Items
                .Where(IsManagedAssemblyFile)
                .Select(item => Path.GetFullPath(Path.Combine(installPath, item.Replace('/', Path.DirectorySeparatorChar))))
                .Where(File.Exists)
                .ToList();

            AddProbeDirectoriesFromDlls(dlls, probeDirectories);

            if (string.Equals(identity.Id, rootIdentity.Id, StringComparison.OrdinalIgnoreCase))
            {
                entryAssemblyPath = SelectEntryAssembly(configuredEntryAssembly, dlls, identity.Id);
            }
        }

        if (entryAssemblyPath is null)
        {
            throw new InvalidOperationException(
                $"插件包 {rootIdentity.Id} {rootIdentity.Version.ToNormalizedString()} 未找到可用的入口程序集。");
        }

        // 入口程序集目录优先探测，其后是依赖包的 lib 目录
        var entryDirectory = Path.GetDirectoryName(entryAssemblyPath)!;
        probeDirectories.RemoveAll(d => string.Equals(d, entryDirectory, StringComparison.OrdinalIgnoreCase));
        probeDirectories.Insert(0, entryDirectory);

        return new PluginLayout(entryAssemblyPath, probeDirectories);
    }

    private static bool IsManagedAssemblyFile(string path)
    {
        return path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
               && !path.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase);
    }

    private static string SelectEntryAssembly(string? configuredEntryAssembly, List<string> dlls, string packageId)
    {
        if (dlls.Count == 0)
            throw new InvalidOperationException($"插件包 {packageId} 的兼容 lib 目录中没有托管程序集。");

        if (!string.IsNullOrWhiteSpace(configuredEntryAssembly))
        {
            var normalized = configuredEntryAssembly.Trim().Replace('\\', '/').TrimStart('/');
            var matched = dlls.FirstOrDefault(d =>
                string.Equals(Path.GetFileName(d), Path.GetFileName(normalized), StringComparison.OrdinalIgnoreCase)
                || d.Replace('\\', '/').EndsWith("/" + normalized, StringComparison.OrdinalIgnoreCase));

            if (matched is null)
            {
                throw new InvalidOperationException(
                    $"插件包 {packageId} 中未找到入口程序集 {configuredEntryAssembly}。" +
                    $"可用程序集：{string.Join(", ", dlls.Select(Path.GetFileName))}");
            }

            return matched;
        }

        var byPackageId = dlls
            .Where(d => string.Equals(Path.GetFileNameWithoutExtension(d), packageId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (byPackageId.Count == 1)
            return byPackageId[0];

        if (dlls.Count == 1)
            return dlls[0];

        throw new InvalidOperationException(
            $"插件包 {packageId} 包含多个程序集，无法自动确定入口程序集，请配置 EntryAssembly。" +
            $"可用程序集：{string.Join(", ", dlls.Select(Path.GetFileName))}");
    }

    private sealed class PluginLayout
    {
        public PluginLayout(string entryAssemblyPath, IReadOnlyList<string> probeDirectories)
        {
            EntryAssemblyPath = entryAssemblyPath;
            ProbeDirectories = probeDirectories;
        }

        public string EntryAssemblyPath { get; }

        public IReadOnlyList<string> ProbeDirectories { get; }
    }
}
