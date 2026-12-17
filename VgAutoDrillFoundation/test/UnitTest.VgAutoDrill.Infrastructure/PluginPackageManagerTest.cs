using DemoContract;
using VgAutoDrill.Infrastructure.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Versioning;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace UnitTest.VgAutoDrill.Infrastructure;

public class PluginPackageManagerTest
{
    private const string ProbePluginName = "DynamicProbePluginSetup";
    private const string LegacyPluginName = "DemoPluginSetup";
    private const string LegacyPackageId = "DemoPlugin";
    private const string PackageTfm = "net6.0";
    private const string PackageId = "DynamicPlugin";

    [Fact]
    public async Task LoadPackageAsync_ResolvesInstallsClosureAndLoadsPlugin()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var handle = await manager.LoadPackageAsync(env.CreateEntry());

        Assert.True(handle.IsLoaded);
        Assert.Same(handle, manager.Find(PackageId));
        Assert.Contains(handle, manager.Plugins);
        Assert.True(File.Exists(handle.Package.PackagePath));
        Assert.EndsWith("dynamicplugin/1.0.0/lib/net6.0/DynamicPlugin.dll",
            handle.Package.PackagePath.Replace('\\', '/'));

        // 共享契约仍来自默认上下文，类型身份一致
        var greeting = handle.GetService<IGreetingPlugin>();
        Assert.NotNull(greeting);
        Assert.Equal("DynamicProbe:pkg", greeting!.Greet("pkg"));
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));

        // 根包与依赖包按全局包目录布局完整落盘
        var resolver = new VersionFolderPathResolver(env.PackageCache);
        foreach (var identity in new[]
                 {
                     new PackageIdentity("DemoContract", NuGetVersion.Parse("1.0.0")),
                     new PackageIdentity("DynamicPlugin", NuGetVersion.Parse("1.0.0"))
                 })
        {
            Assert.True(File.Exists(resolver.GetNupkgMetadataPath(identity.Id, identity.Version)));
            Assert.True(File.Exists(resolver.GetHashPath(identity.Id, identity.Version)));
            Assert.True(File.Exists(resolver.GetPackageFilePath(identity.Id, identity.Version)));
        }

        Assert.True(File.Exists(Path.Combine(
            env.PackageCache, "democontract", "1.0.0", "lib", "net6.0", "DemoContract.dll")));
        // 依赖范围 >=1.0.0 且源中存在 2.0.0，默认 Lowest 行为应选中 1.0.0
        Assert.False(Directory.Exists(Path.Combine(env.PackageCache, "democontract", "2.0.0")));

        Assert.True(await manager.UnloadAsync(PackageId));
        Assert.False(handle.IsLoaded);
        Assert.Null(handle.Services);
        Assert.Null(manager.Find(PackageId));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task InstallAsync_BuildsDependencyFirstPlanAndProbeDirectories()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var installer = new NuGetPluginInstaller(new NuGetLoggerAdapter(null));
        var result = await installer.InstallAsync(
            env.CreateEntry(),
            env.PackageCache,
            NuGetFramework.ParseFolder(PackageTfm),
            CancellationToken.None);

        Assert.Equal(new[] { "DemoContract", PackageId }, result.Packages.Select(p => p.Id));
        Assert.Equal(PackageId, result.RootPackage.Id);
        Assert.Equal("1.0.0", result.RootPackage.Version.ToNormalizedString());

        var entryDirectory = Path.GetDirectoryName(result.EntryAssemblyPath)!;
        var dependencyDirectory = Path.Combine(env.PackageCache, "democontract", "1.0.0", "lib", "net6.0");
        Assert.Equal(entryDirectory, result.ProbeDirectories[0]);
        Assert.Contains(dependencyDirectory, result.ProbeDirectories, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(2, result.ProbeDirectories.Count);
    }

    [Fact]
    public async Task LoadConfiguredPackagesAsync_LoadsEnabledEntries_AndIsIdempotent()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PluginPackageOptions:0:SetupItemName"] = ProbePluginName,
                ["PluginPackageOptions:0:PackageId"] = PackageId,
                ["PluginPackageOptions:0:PackageVersion"] = "1.0.0",
                ["PluginPackageOptions:0:PackageSource"] = env.SourceDirectory,
                ["PluginPackageOptions:0:PackageCache"] = env.PackageCache,
                ["PluginPackageOptions:0:EntryAssembly"] = "DynamicPlugin.dll",
                ["PluginPackageOptions:0:TargetFramework"] = PackageTfm,
                ["PluginPackageOptions:0:Enabled"] = "true",

                ["PluginPackageOptions:1:SetupItemName"] = "DisabledPluginSetup",
                ["PluginPackageOptions:1:PackageId"] = "Missing.Package",
                ["PluginPackageOptions:1:PackageSource"] = env.SourceDirectory,
                ["PluginPackageOptions:1:PackageCache"] = env.PackageCache,
                ["PluginPackageOptions:1:Enabled"] = "false"
            })
            .Build();

        var manager = new PluginPackageManager(configuration);
        var loaded = await manager.LoadConfiguredPackagesAsync();

        var handle = Assert.Single(loaded);
        Assert.Equal(ProbePluginName, handle.Package.SetupItemName);
        Assert.Equal("DynamicProbe:cfg", handle.GetService<IGreetingPlugin>()?.Greet("cfg"));

        // 重复调用跳过已加载插件；Enabled=false 的条目即使包不存在也不会触发安装
        Assert.Empty(await manager.LoadConfiguredPackagesAsync());
        Assert.Single(manager.Plugins);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadConfiguredPackagesAsync_IsolatesSingleFailures()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PluginPackageOptions:0:SetupItemName"] = ProbePluginName,
                ["PluginPackageOptions:0:PackageId"] = PackageId,
                ["PluginPackageOptions:0:PackageVersion"] = "1.0.0",
                ["PluginPackageOptions:0:PackageSource"] = env.SourceDirectory,
                ["PluginPackageOptions:0:PackageCache"] = env.PackageCache,
                ["PluginPackageOptions:0:TargetFramework"] = PackageTfm,
                ["PluginPackageOptions:0:Enabled"] = "true",

                ["PluginPackageOptions:1:SetupItemName"] = "MissingPackageSetup",
                ["PluginPackageOptions:1:PackageId"] = "Not.Exists",
                ["PluginPackageOptions:1:PackageSource"] = env.SourceDirectory,
                ["PluginPackageOptions:1:PackageCache"] = env.PackageCache,
                ["PluginPackageOptions:1:TargetFramework"] = PackageTfm,
                ["PluginPackageOptions:1:Enabled"] = "true",

                ["PluginPackageOptions:2:SetupItemName"] = "MissingVersionSetup",
                ["PluginPackageOptions:2:PackageId"] = "Missing.Version",
                ["PluginPackageOptions:2:PackageVersion"] = "9.9.9",
                ["PluginPackageOptions:2:PackageSource"] = env.SourceDirectory,
                ["PluginPackageOptions:2:PackageCache"] = env.PackageCache,
                ["PluginPackageOptions:2:TargetFramework"] = PackageTfm,
                ["PluginPackageOptions:2:Enabled"] = "true",

                ["PluginPackageOptions:3:SetupItemName"] = "DisabledSetup",
                ["PluginPackageOptions:3:PackageId"] = "Disabled.Package",
                ["PluginPackageOptions:3:PackageSource"] = env.SourceDirectory,
                ["PluginPackageOptions:3:PackageCache"] = env.PackageCache,
                ["PluginPackageOptions:3:Enabled"] = "false"
            })
            .Build();

        var manager = new PluginPackageManager(configuration);
        var loaded = await manager.LoadConfiguredPackagesAsync();

        var handle = Assert.Single(loaded);
        Assert.Equal(ProbePluginName, handle.Package.SetupItemName);
        Assert.NotNull(handle.GetService<IGreetingPlugin>());
        Assert.Same(handle, manager.Find(PackageId));
        Assert.Null(manager.Find("Not.Exists"));
        Assert.Null(manager.Find("Missing.Version"));
        Assert.Null(manager.Find("Disabled.Package"));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_RejectsInvalidOrMissingPackages()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());

        var disabled = env.CreateEntry();
        disabled.Enabled = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadPackageAsync(disabled));

        var missingId = env.CreateEntry();
        missingId.PackageId = "Not.Exists";
        var missingIdError = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadPackageAsync(missingId));
        Assert.Contains("未找到包", missingIdError.Message);

        var missingVersion = env.CreateEntry();
        missingVersion.PackageVersion = "9.9.9";
        var missingVersionError = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadPackageAsync(missingVersion));
        Assert.Contains("9.9.9", missingVersionError.Message);

        var badVersion = env.CreateEntry();
        badVersion.PackageVersion = "not-a-version";
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadPackageAsync(badVersion));

        // PackageId 为空被拒绝
        var emptyPackageId = env.CreateEntry(packageId: string.Empty);
        var emptyIdError = await Assert.ThrowsAsync<ArgumentException>(() => manager.LoadPackageAsync(emptyPackageId));
        Assert.Contains("PackageId", emptyIdError.Message);

        // 同 PackageId 重复加载被拒绝
        var entry = env.CreateEntry();
        var loaded = await manager.LoadPackageAsync(entry);
        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadPackageAsync(entry));
        Assert.Contains("已加载", duplicate.Message);
        Assert.Same(loaded, manager.Find(PackageId));

        await manager.DisposeAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task LoadPackageAsync_BlankPackageVersion_UsesAutomaticVersionSelection(string? packageVersion)
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry();
        entry.PackageVersion = packageVersion!;

        var handle = await manager.LoadPackageAsync(entry);

        Assert.True(handle.IsLoaded);
        Assert.Equal(PackageId, handle.Package.PackageId);
        Assert.EndsWith(
            "dynamicplugin/1.0.0/lib/net6.0/DynamicPlugin.dll",
            handle.Package.PackagePath.Replace('\\', '/'));
        Assert.Equal("DynamicProbe:auto", handle.GetService<IGreetingPlugin>()?.Greet("auto"));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_TrimmedPrereleasePackageVersion_IsAccepted()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage(version: "1.0.0-beta.1");
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry(packageVersion: "  1.0.0-beta.1  ");

        var handle = await manager.LoadPackageAsync(entry);

        Assert.True(handle.IsLoaded);
        Assert.EndsWith(
            "dynamicplugin/1.0.0-beta.1/lib/net6.0/DynamicPlugin.dll",
            handle.Package.PackagePath.Replace('\\', '/'));
        Assert.Equal("DynamicProbe:prerelease", handle.GetService<IGreetingPlugin>()?.Greet("prerelease"));

        await manager.DisposeAsync();
    }

    [Theory]
    [InlineData("not-a-version")]
    [InlineData("1.0.0 beta")]
    [InlineData("1..0")]
    [InlineData("1.0.0-")]
    [InlineData("-1.0.0")]
    public async Task LoadPackageAsync_MalformedPackageVersion_RejectsBeforeInstallOrCacheAccess(string packageVersion)
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var loadingRaised = false;
        manager.Loading += _ => loadingRaised = true;
        var entry = env.CreateEntry(packageVersion: packageVersion);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadPackageAsync(entry));

        Assert.Contains("PackageVersion", exception.Message);
        Assert.Contains(packageVersion, exception.Message);
        Assert.False(loadingRaised);
        Assert.Empty(manager.Plugins);
        Assert.Null(manager.Find(PackageId));
        Assert.False(Directory.Exists(env.PackageCache));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadConfiguredPackagesAsync_InvalidPackageVersion_IsIsolatedAndOtherPluginsLoad()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var badEntry = env.CreateEntry(packageVersion: "not a version");
        var validEntry = env.CreateEntry();
        var manager = new PluginPackageManager(BuildPackageConfiguration(badEntry, validEntry));

        var loaded = await manager.LoadConfiguredPackagesAsync();

        var handle = Assert.Single(loaded);
        Assert.Equal(PackageId, handle.Package.PackageId);
        Assert.True(handle.IsLoaded);
        Assert.Same(handle, manager.Find(PackageId));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task TryLoadCachedPackageAsync_InvalidPackageVersion_DoesNotUseCache()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        await PopulateCacheAsync(env, env.CreateEntry());
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry(packageVersion: "not-a-version");

        Assert.Null(await manager.TryLoadCachedPackageAsync(entry));
        Assert.Empty(manager.Plugins);
        Assert.Null(manager.Find(PackageId));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task TryLoadCachedPackageAsync_BlankPackageVersion_SelectsCachedHighestVersion()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        await PopulateCacheAsync(env, env.CreateEntry());
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry(packageVersion: "   ");

        var handle = await manager.TryLoadCachedPackageAsync(entry);

        Assert.NotNull(handle);
        Assert.True(handle!.IsLoaded);
        Assert.EndsWith(
            "dynamicplugin/1.0.0/lib/net6.0/DynamicPlugin.dll",
            handle.Package.PackagePath.Replace('\\', '/'));
        Assert.Equal("DynamicProbe:cached-auto", handle.GetService<IGreetingPlugin>()?.Greet("cached-auto"));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task InstallAsync_InvalidPackageVersion_ThrowsBeforeResolvingPackageSource()
    {
        using var env = new PackageTestEnvironment();
        var entry = env.CreateEntry(packageVersion: "not-a-version");
        entry.PackageSource = "missing-source-directory";
        var installer = new NuGetPluginInstaller(new NuGetLoggerAdapter(null));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => installer.InstallAsync(
            entry,
            env.PackageCache,
            NuGetFramework.ParseFolder(PackageTfm),
            CancellationToken.None));

        Assert.Contains("PackageVersion", exception.Message);
        Assert.False(Directory.Exists(env.PackageCache));
    }

    [Fact]
    public async Task LoadPackageAsync_LegacyPluginWithoutDynamicInterface_WorksInIsolatedContainer()
    {
        using var env = new PackageTestEnvironment();
        env.CreateLegacyPluginPackage();

        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry(LegacyPluginName, LegacyPackageId, "1.0.0");

        var handle = await manager.LoadPackageAsync(entry);

        Assert.True(handle.IsLoaded);
        Assert.Same(handle, manager.Find(LegacyPackageId));
        Assert.Contains(handle, manager.Plugins);

        // 旧插件只实现 IPluginSetupItem，也能作为包插件加载；
        // 共享契约类型身份一致，包内 JSON 配置随 lib 资产部署并绑定成功
        var greeting = handle.GetService<IGreetingPlugin>();
        Assert.NotNull(greeting);
        Assert.Equal(
            "[Extra] 你好，这是通过配置文件注入的插件, Tester! (by DemoPlugin) [Extra-Suffix]",
            greeting!.Greet("Tester"));
        Assert.Same(greeting, handle.GetService<IGreetingPlugin>());
        Assert.Same(greeting, manager.GetService<IGreetingPlugin>(LegacyPackageId));

        Assert.True(await manager.UnloadAsync(LegacyPackageId));
        Assert.False(handle.IsLoaded);
        Assert.Null(handle.Services);
        Assert.Null(handle.GetService<IGreetingPlugin>());
        Assert.Null(manager.Find(LegacyPackageId));
        Assert.False(await manager.UnloadAsync(LegacyPackageId));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_DuplicatePackageId_RejectedEvenWithDifferentSetupItemName()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());

        var handle = await manager.LoadPackageAsync(env.CreateEntry());
        Assert.Same(handle, manager.Find(PackageId));
        Assert.Null(manager.Find(ProbePluginName));

        var duplicate = env.CreateEntry("DifferentSetupName", PackageId, "1.0.0");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadPackageAsync(duplicate));
        Assert.Contains("已加载", error.Message);
        Assert.Contains(PackageId, error.Message);
        Assert.Single(manager.Plugins);
        Assert.Same(handle, manager.Find(PackageId));

        Assert.True(await manager.UnloadAsync(PackageId));
        Assert.Null(manager.Find(PackageId));
        Assert.False(await manager.UnloadAsync(ProbePluginName));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_DifferentPackageIds_AreStoredAndUnloadedIndependently()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        env.CreatePackage("Other.Plugin", "1.0.0", new[]
        {
            (env.PluginAssemblyPath, $"lib/{PackageTfm}/DynamicPlugin.dll"),
            (env.ProbeConfigFile, $"lib/{PackageTfm}/DynamicProbePlugin.json")
        });

        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        const string otherPackageId = "Other.Plugin";

        var first = await manager.LoadPackageAsync(env.CreateEntry(ProbePluginName, PackageId, "1.0.0"));
        var second = await manager.LoadPackageAsync(env.CreateEntry(ProbePluginName, otherPackageId, "1.0.0"));

        Assert.Equal(2, manager.Plugins.Count);
        Assert.Same(first, manager.Find(PackageId));
        Assert.Same(second, manager.Find(otherPackageId));
        Assert.NotSame(first, second);
        Assert.Same(first.GetService<IGreetingPlugin>(), manager.GetService<IGreetingPlugin>(PackageId));
        Assert.Same(second.GetService<IGreetingPlugin>(), manager.GetService<IGreetingPlugin>(otherPackageId));

        Assert.True(await manager.UnloadAsync(otherPackageId));
        Assert.False(second.IsLoaded);
        Assert.Null(manager.Find(otherPackageId));
        Assert.True(first.IsLoaded);
        Assert.Same(first, manager.Find(PackageId));
        Assert.Single(manager.Plugins);

        await manager.DisposeAsync();
        Assert.False(first.IsLoaded);
        Assert.Empty(manager.Plugins);
    }

    [Fact]
    public async Task LoadPackageAsync_ProbePlugin_InvokesDynamicLifecycleHooksInOrder()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var handle = await manager.LoadPackageAsync(env.CreateEntry());

        var greeting = handle.GetService<IGreetingPlugin>();
        Assert.NotNull(greeting);
        Assert.Equal("DynamicProbe:abc", greeting!.Greet("abc"));

        var info = handle.GetService<IPluginInfo>();
        Assert.NotNull(info);
        Assert.Equal("DynamicPlugin", info!.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(info.Version));
        Assert.False(string.IsNullOrWhiteSpace(info.Description));

        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));

        Assert.True(await manager.UnloadAsync(PackageId));
        Assert.Equal(
            new[] { "Install", "OnLoaded:DynamicProbe:loaded", "OnUnloading" },
            ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task ReloadPackageAsync_UnloadsCollectibleContextAndReinstalls()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry();

        var (firstHandle, weakAssembly) = LoadPackageAndCaptureWeakAssembly(manager, entry);
        Assert.True(weakAssembly.IsAlive);

        var secondHandle = await manager.ReloadPackageAsync(PackageId);
        Assert.False(firstHandle.IsLoaded);
        Assert.Null(firstHandle.Services);
        Assert.True(secondHandle.IsLoaded);
        Assert.NotSame(firstHandle, secondHandle);
        Assert.Equal("DynamicProbe:reloaded", secondHandle.GetService<IGreetingPlugin>()?.Greet("reloaded"));
        Assert.Equal(
            new[]
            {
                "Install", "OnLoaded:DynamicProbe:loaded",
                "OnUnloading",
                "Install", "OnLoaded:DynamicProbe:loaded"
            },
            ReadProbeStages(probeFile));

        CollectGarbage();
        Assert.False(weakAssembly.IsAlive, "包插件卸载后程序集仍被引用，可回收加载上下文未卸载。");

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_InstallFailure_DoesNotRegisterPlugin_AndAllowsRetry()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig(throwAt: "Install");
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadPackageAsync(env.CreateEntry()));
        Assert.Empty(manager.Plugins);
        Assert.Null(manager.Find(PackageId));
        Assert.Equal(new[] { "Install" }, ReadProbeStages(probeFile));

        // 修复已安装插件配置后可重新加载，证明失败加载未残留占用同名插件或半初始化的容器
        env.OverwriteInstalledProbeConfig();
        var handle = await manager.LoadPackageAsync(env.CreateEntry());
        Assert.True(handle.IsLoaded);
        Assert.Equal(
            new[] { "Install", "Install", "OnLoaded:DynamicProbe:loaded" },
            ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_OnLoadedFailure_RollsBackUnloadingHook_AndReleasesPlugin()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig(throwAt: "OnLoaded");
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadPackageAsync(env.CreateEntry()));
        Assert.Empty(manager.Plugins);
        Assert.Null(manager.Find(PackageId));
        // OnLoaded 失败时回滚调用 OnUnloading，释放已创建的外部资源
        Assert.Equal(
            new[] { "Install", "OnLoaded:DynamicProbe:loaded", "OnUnloading" },
            ReadProbeStages(probeFile));

        // 回滚后管理器仍可正常加载同一插件
        env.OverwriteInstalledProbeConfig();
        var handle = await manager.LoadPackageAsync(env.CreateEntry());
        Assert.True(handle.IsLoaded);
        Assert.Same(handle, manager.Find(PackageId));
        Assert.Equal(
            new[]
            {
                "Install", "OnLoaded:DynamicProbe:loaded", "OnUnloading",
                "Install", "OnLoaded:DynamicProbe:loaded"
            },
            ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_UnloadCallbackThrows_StillReleasesPluginAndReturnsTrue()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig(throwAt: "OnUnloading");
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());

        var handle = await manager.LoadPackageAsync(env.CreateEntry());
        Assert.True(await manager.UnloadAsync(PackageId));

        Assert.False(handle.IsLoaded);
        Assert.Null(handle.Services);
        Assert.Null(manager.Find(PackageId));
        Assert.Empty(manager.Plugins);
        Assert.Equal(
            new[] { "Install", "OnLoaded:DynamicProbe:loaded", "OnUnloading" },
            ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadAndUnload_RaiseLifecycleEventsInOrderWithPackageEntry()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry();

        var events = new List<string>();
        var payloads = new Dictionary<string, PluginPackageEntry>();
        var foundStates = new Dictionary<string, bool>();
        void Record(string name, PluginPackageEntry packageEntry)
        {
            events.Add(name);
            payloads[name] = packageEntry;
            foundStates[name] = manager.Find(PackageId) is not null;
        }

        manager.Loading += e => Record(nameof(IPluginPackageManager.Loading), e);
        manager.Loaded += e => Record(nameof(IPluginPackageManager.Loaded), e);
        manager.UnLoading += e => Record(nameof(IPluginPackageManager.UnLoading), e);
        manager.UnLoaded += e => Record(nameof(IPluginPackageManager.UnLoaded), e);

        var handle = await manager.LoadPackageAsync(entry);

        Assert.True(handle.IsLoaded);
        Assert.Equal(new[] { "Loading", "Loaded" }, events);
        Assert.Same(entry, payloads["Loading"]);
        Assert.Same(entry, payloads["Loaded"]);
        Assert.False(foundStates["Loading"]);
        Assert.True(foundStates["Loaded"]);

        Assert.True(await manager.UnloadAsync(PackageId));

        Assert.Equal(new[] { "Loading", "Loaded", "UnLoading", "UnLoaded" }, events);
        Assert.Same(entry, payloads["UnLoading"]);
        Assert.Same(entry, payloads["UnLoaded"]);
        Assert.True(foundStates["UnLoading"]);
        Assert.False(foundStates["UnLoaded"]);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_Failure_RaisesLoadingWithoutLoaded()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig(throwAt: "Install");
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var events = new List<string>();
        manager.Loading += _ => events.Add("Loading");
        manager.Loaded += _ => events.Add("Loaded");

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadPackageAsync(env.CreateEntry()));

        Assert.Equal(new[] { "Loading" }, events);
        Assert.Empty(manager.Plugins);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task ReloadPackageAsync_RaisesUnloadThenLoadEvents()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var events = new List<string>();
        manager.Loading += _ => events.Add("Loading");
        manager.Loaded += _ => events.Add("Loaded");
        manager.UnLoading += _ => events.Add("UnLoading");
        manager.UnLoaded += _ => events.Add("UnLoaded");

        var entry = env.CreateEntry();
        await manager.LoadPackageAsync(entry);
        events.Clear();

        var handle = await manager.ReloadPackageAsync(PackageId);

        Assert.True(handle.IsLoaded);
        Assert.Equal(new[] { "UnLoading", "UnLoaded", "Loading", "Loaded" }, events);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LifecycleEvents_SubscriberException_DoesNotBreakLoadOrUnload()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());

        manager.Loading += _ => throw new InvalidOperationException("Loading subscriber failure");
        manager.Loaded += _ => throw new InvalidOperationException("Loaded subscriber failure");
        manager.UnLoading += _ => throw new InvalidOperationException("UnLoading subscriber failure");
        manager.UnLoaded += _ => throw new InvalidOperationException("UnLoaded subscriber failure");

        var handle = await manager.LoadPackageAsync(env.CreateEntry());
        Assert.True(handle.IsLoaded);

        Assert.True(await manager.UnloadAsync(PackageId));
        Assert.False(handle.IsLoaded);
        Assert.Empty(manager.Plugins);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_PopulatesPackageDescriptionFromNuspec()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry();

        var handle = await manager.LoadPackageAsync(entry);

        Assert.Equal("DynamicPlugin test package", entry.PackageDescription);
        Assert.Equal("DynamicPlugin test package", handle.Package.PackageDescription);
        Assert.Equal("DynamicPlugin test package", handle.GetService<IPluginInfo>()?.Description);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_EmptyNuspecDescription_SetsEmptyString()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage(description: "placeholder");
        env.ClearPluginPackageDescription();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry();
        entry.PackageDescription = "stale";

        var handle = await manager.LoadPackageAsync(entry);

        Assert.Equal(string.Empty, entry.PackageDescription);
        Assert.Equal(string.Empty, handle.Package.PackageDescription);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_MissingProbeConfig_UsesDefaultsAndLoadsPlugin()
    {
        using var env = new PackageTestEnvironment();
        env.CreateContractPackages();
        env.CreatePluginPackage(includeProbeConfig: false);
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());

        var handle = await manager.LoadPackageAsync(env.CreateEntry());

        Assert.True(handle.IsLoaded);
        Assert.Same(handle, manager.Find(PackageId));
        Assert.Equal("DynamicProbe:default", handle.GetService<IGreetingPlugin>()?.Greet("default"));
        Assert.NotNull(handle.GetService<IPluginInfo>());

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_MalformedProbeConfig_ThrowsClearErrorAndDoesNotRegisterPlugin()
    {
        using var env = new PackageTestEnvironment();
        env.WriteRawProbeConfig("{ \"DynamicProbe\": { \"ProbeFile\": ");
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadPackageAsync(env.CreateEntry()));

        Assert.Contains("探针插件配置文件格式错误", error.Message);
        Assert.Contains("DynamicProbePlugin.json", error.Message);
        Assert.IsAssignableFrom<JsonException>(error.InnerException);
        Assert.Empty(manager.Plugins);
        Assert.Null(manager.Find(PackageId));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_MalformedProbeConfig_CanRetryAfterFix()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteRawProbeConfig("not-json");
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry();

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadPackageAsync(entry));

        env.OverwriteInstalledProbeConfig(probeFile: probeFile);
        var handle = await manager.LoadPackageAsync(entry);

        Assert.True(handle.IsLoaded);
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public void ShippedProbeConfig_ConfiguresProbeFile()
    {
        var configPath = Path.Combine(AppContext.BaseDirectory, "plugins", "DynamicPlugin", "DynamicProbePlugin.json");
        Assert.True(File.Exists(configPath), $"未找到随插件部署的配置文件：{configPath}");

        var configuration = new ConfigurationBuilder()
            .AddJsonFile(configPath, optional: false, reloadOnChange: false)
            .Build();

        Assert.Equal("probe.log", configuration["DynamicProbe:ProbeFile"]);
        Assert.True(string.IsNullOrEmpty(configuration["DynamicProbe:ThrowAt"]));
    }

    [Fact]
    public async Task LoadPackageAsync_RelativeProbeFile_ResolvesUnderPluginsCacheAndCreatesDirectory()
    {
        using var env = new PackageTestEnvironment();
        var relativeProbeFile = Path.Combine("plugins-cache", $"probe-{Guid.NewGuid():N}.log");
        var fullProbeFile = Path.Combine(AppContext.BaseDirectory, relativeProbeFile);
        if (File.Exists(fullProbeFile))
            File.Delete(fullProbeFile);

        env.WriteRawProbeConfig(JsonSerializer.Serialize(new
        {
            DynamicProbe = new
            {
                ProbeFile = relativeProbeFile,
                ThrowAt = (string?)null
            }
        }));
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        try
        {
            var handle = await manager.LoadPackageAsync(env.CreateEntry());

            Assert.True(handle.IsLoaded);
            Assert.True(File.Exists(fullProbeFile), $"相对 ProbeFile 未解析到宿主目录下的 plugins-cache：{fullProbeFile}");
            Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(fullProbeFile));

            await manager.DisposeAsync();
        }
        finally
        {
            if (File.Exists(fullProbeFile))
                File.Delete(fullProbeFile);
        }
    }

    [Fact]
    public async Task ReloadPackageAsync_UnknownPlugin_ThrowsInvalidOperation()
    {
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ReloadPackageAsync("NotLoadedPlugin"));
        await manager.DisposeAsync();
    }

    [Fact]
    public async Task DisposedManager_RejectsFurtherOperations()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry();

        var handle = await manager.LoadPackageAsync(entry);
        await manager.DisposeAsync();
        Assert.Empty(manager.Plugins);
        Assert.False(handle.IsLoaded);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => manager.LoadPackageAsync(entry));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => manager.UnloadAsync(PackageId));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => manager.ReloadPackageAsync(PackageId));
        Assert.Throws<ObjectDisposedException>(() => manager.Discover(env.SourceDirectory));

        // 幂等释放
        await manager.DisposeAsync();
    }

    [Fact]
    public async Task PackageWithMultipleAssemblies_RequiresExplicitEntryAssembly()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();

        // 包 ID 与入口程序集名不一致，且 lib 中有多个 DLL：未配置 EntryAssembly 时应给出明确错误
        var ambiguousId = "Ambiguous.Package";
        env.CreatePackage(ambiguousId, "1.0.0", new[]
        {
            (env.PluginAssemblyPath, $"lib/{PackageTfm}/DynamicPlugin.dll"),
            (env.ContractAssemblyPath, $"lib/{PackageTfm}/DemoContract.dll"),
            (env.ProbeConfigFile, $"lib/{PackageTfm}/DynamicProbePlugin.json"),
        });

        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry(ProbePluginName, ambiguousId, "1.0.0");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.LoadPackageAsync(entry));
        Assert.Contains("EntryAssembly", error.Message);

        entry.EntryAssembly = "DynamicPlugin.dll";
        var handle = await manager.LoadPackageAsync(entry);
        Assert.Equal("DynamicProbe:explicit", handle.GetService<IGreetingPlugin>()?.Greet("explicit"));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task AddPluginRuntime_RegistersSamePackageManagerInstance_AndDisposesWithProvider()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPluginRuntime(configuration);

        var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<IPluginPackageManager>();
        Assert.Same(manager, provider.GetRequiredService<IPluginPackageManager>());

        var handle = await manager.LoadPackageAsync(env.CreateEntry());
        Assert.NotNull(handle.GetService<IGreetingPlugin>());

        // 宿主容器释放时同步卸载包插件
        await provider.DisposeAsync();
        Assert.False(handle.IsLoaded);
        Assert.Empty(manager.Plugins);
    }

    [Fact]
    public async Task Discover_FindsPluginPackage_AndSkipsDependencyPackages()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());

        var result = manager.Discover(env.SourceDirectory);

        Assert.Empty(result.Errors);
        var discovered = Assert.Single(result.Plugins);
        Assert.Equal(ProbePluginName, discovered.SetupItemName);
        Assert.Equal(PackageId, discovered.PackageId);
        Assert.Equal("1.0.0", discovered.PackageVersion);
        Assert.Equal("DynamicPlugin.dll", discovered.EntryAssembly);
        Assert.Equal(Path.GetFullPath(env.SourceDirectory), discovered.PackageSource);
        Assert.Equal(Path.Combine(Path.GetFullPath(env.SourceDirectory), "DynamicPlugin.1.0.0.nupkg"), discovered.PackagePath);
        Assert.Equal("DynamicPlugin test package", discovered.PackageDescription);
        Assert.True(discovered.Enabled);
        Assert.True(File.Exists(discovered.PackagePath));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task Discover_PrefersHighestCompatiblePackageVersion()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreatePluginPackage("1.0.0");
        env.CreatePluginPackage("2.0.0");
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());

        var result = manager.Discover(env.SourceDirectory);

        Assert.Empty(result.Errors);
        var discovered = Assert.Single(result.Plugins);
        Assert.Equal("2.0.0", discovered.PackageVersion);
        Assert.EndsWith("DynamicPlugin.2.0.0.nupkg", discovered.PackagePath);
        Assert.True(File.Exists(discovered.PackagePath));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task Discover_ReportsDuplicatePluginNameAcrossDifferentPackages()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreatePluginPackage();
        env.CreatePackage("Other.Plugin", "1.0.0", new[]
        {
            (env.PluginAssemblyPath, $"lib/{PackageTfm}/DynamicPlugin.dll"),
            (env.ProbeConfigFile, $"lib/{PackageTfm}/DynamicProbePlugin.json")
        });
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());

        var result = manager.Discover(env.SourceDirectory);

        var discovered = Assert.Single(result.Plugins);
        Assert.Equal(PackageId, discovered.PackageId);
        Assert.Contains(result.Errors, error => error.Contains("重复插件名"));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task Discover_ReportsMalformedNupkg_WithoutThrowing()
    {
        using var env = new PackageTestEnvironment();
        File.WriteAllText(Path.Combine(env.SourceDirectory, "broken.nupkg"), "not a zip");
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());

        var result = manager.Discover(env.SourceDirectory);

        Assert.Empty(result.Plugins);
        Assert.Contains(result.Errors, error => error.Contains("broken.nupkg"));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task Discover_ThrowsForMissingPackageSourceDirectory()
    {
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var missing = Path.Combine(Path.GetTempPath(), "InteVega.CBB.Plugin.Tests", Guid.NewGuid().ToString("N"));
        Assert.Throws<DirectoryNotFoundException>(() => manager.Discover(missing));
        await manager.DisposeAsync();
    }

    [Fact]
    public async Task TryLoadCachedPackageAsync_CacheHit_LoadsFromCacheWithoutPackageSource()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var cachedEntry = env.CreateEntry();
        await PopulateCacheAsync(env, cachedEntry);

        // 删除包源，确保缓存命中路径不触发依赖解析、解压或安装
        Directory.Delete(env.SourceDirectory, recursive: true);

        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var handle = await manager.TryLoadCachedPackageAsync(env.CreateEntry());

        Assert.NotNull(handle);
        Assert.True(handle!.IsLoaded);
        Assert.Same(handle, manager.Find(PackageId));
        Assert.Contains(handle, manager.Plugins);
        Assert.Equal("DynamicPlugin test package", handle.Package.PackageDescription);
        Assert.EndsWith(
            "dynamicplugin/1.0.0/lib/net6.0/DynamicPlugin.dll",
            handle.Package.PackagePath.Replace('\\', '/'));
        Assert.Equal("DynamicProbe:cached", handle.GetService<IGreetingPlugin>()?.Greet("cached"));
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadConfiguredPackagesAsync_CacheHit_SkipsExtractionAndLoadsConfiguredPlugin()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var cachedEntry = env.CreateEntry();
        await PopulateCacheAsync(env, cachedEntry);

        Directory.Delete(env.SourceDirectory, recursive: true);

        var manager = new PluginPackageManager(BuildPackageConfiguration(cachedEntry));
        var loaded = await manager.LoadConfiguredPackagesAsync();

        var handle = Assert.Single(loaded);
        Assert.True(handle.IsLoaded);
        Assert.Same(handle, manager.Find(PackageId));
        Assert.EndsWith(
            "dynamicplugin/1.0.0/lib/net6.0/DynamicPlugin.dll",
            handle.Package.PackagePath.Replace('\\', '/'));
        Assert.Equal("DynamicProbe:configured", handle.GetService<IGreetingPlugin>()?.Greet("configured"));
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task TryLoadCachedPackageAsync_DisabledPackage_ReturnsNullAndDoesNotLoad()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        await PopulateCacheAsync(env, env.CreateEntry());

        var disabledEntry = env.CreateEntry();
        disabledEntry.Enabled = false;
        var manager = new PluginPackageManager(BuildPackageConfiguration(disabledEntry));

        Assert.Null(await manager.TryLoadCachedPackageAsync(disabledEntry));
        Assert.Empty(await manager.LoadConfiguredPackagesAsync());
        Assert.Empty(manager.Plugins);
        Assert.Null(manager.Find(PackageId));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task TryLoadCachedPackageAsync_CacheMissing_ReturnsNullWithoutInstalling()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());

        var handle = await manager.TryLoadCachedPackageAsync(env.CreateEntry());

        Assert.Null(handle);
        Assert.Empty(manager.Plugins);
        Assert.Null(manager.Find(PackageId));
        Assert.False(Directory.Exists(env.PackageCache));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadConfiguredPackagesAsync_CacheMissing_FallsBackToInstallAndLoad()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        Assert.False(Directory.Exists(env.PackageCache));

        var manager = new PluginPackageManager(BuildPackageConfiguration(env.CreateEntry()));
        var loaded = await manager.LoadConfiguredPackagesAsync();

        var handle = Assert.Single(loaded);
        Assert.True(handle.IsLoaded);
        Assert.Same(handle, manager.Find(PackageId));
        Assert.Equal("DynamicProbe:fallback", handle.GetService<IGreetingPlugin>()?.Greet("fallback"));
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));
        // 回退路径完成解压安装：缓存目录落盘且记录安装元数据
        var resolver = new VersionFolderPathResolver(env.PackageCache);
        Assert.True(File.Exists(resolver.GetNupkgMetadataPath(PackageId, NuGetVersion.Parse("1.0.0"))));
        Assert.True(File.Exists(Path.Combine(
            env.PackageCache, "dynamicplugin", "1.0.0", "lib", PackageTfm, "DynamicPlugin.dll")));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadConfiguredPackagesAsync_IncompleteCache_FallsBackToExtractionAndLoad()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        // 缓存目录存在但缺少解压后的入口程序集
        Directory.CreateDirectory(Path.Combine(
            env.PackageCache, "dynamicplugin", "1.0.0", "lib", PackageTfm));

        var manager = new PluginPackageManager(BuildPackageConfiguration(env.CreateEntry()));
        Assert.Null(await manager.TryLoadCachedPackageAsync(env.CreateEntry()));
        Assert.Empty(manager.Plugins);

        var loaded = await manager.LoadConfiguredPackagesAsync();

        var handle = Assert.Single(loaded);
        Assert.True(handle.IsLoaded);
        Assert.Equal("DynamicProbe:repaired", handle.GetService<IGreetingPlugin>()?.Greet("repaired"));
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));
        Assert.True(File.Exists(Path.Combine(
            env.PackageCache, "dynamicplugin", "1.0.0", "lib", PackageTfm, "DynamicPlugin.dll")));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadConfiguredPackagesAsync_CorruptCachedDll_FallsBackToExtractionAndLoad()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        // 缓存中存在损坏的入口程序集：缓存加载失败且不得注册句柄
        var corruptDll = Path.Combine(
            env.PackageCache, "dynamicplugin", "1.0.0", "lib", PackageTfm, "DynamicPlugin.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(corruptDll)!);
        File.WriteAllText(corruptDll, "not a valid managed assembly");

        var manager = new PluginPackageManager(BuildPackageConfiguration(env.CreateEntry()));
        Assert.Null(await manager.TryLoadCachedPackageAsync(env.CreateEntry()));
        Assert.Empty(manager.Plugins);
        Assert.Null(manager.Find(PackageId));

        var loaded = await manager.LoadConfiguredPackagesAsync();

        var handle = Assert.Single(loaded);
        Assert.True(handle.IsLoaded);
        Assert.Equal("DynamicProbe:recovered", handle.GetService<IGreetingPlugin>()?.Greet("recovered"));
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task TryLoadCachedPackageAsync_AssemblyWithoutSetupType_ReturnsNullWithoutRegistering()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        // 缓存 DLL 是合法托管程序集但不包含插件安装类：加载失败后返回 null 且不留半初始化状态
        var cachedDll = Path.Combine(
            env.PackageCache, "dynamicplugin", "1.0.0", "lib", PackageTfm, "DynamicPlugin.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(cachedDll)!);
        File.Copy(env.ContractAssemblyPath, cachedDll);

        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry();

        Assert.Null(await manager.TryLoadCachedPackageAsync(entry));
        Assert.Empty(manager.Plugins);
        Assert.Null(manager.Find(PackageId));
        Assert.Equal(string.Empty, entry.PackagePath);
        Assert.Equal(string.Empty, entry.PackageDescription);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadConfiguredPackagesAsync_MixedCachedUncachedAndDisabled_LoadsIndependently()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        const string otherPackageId = "Other.Plugin";
        env.CreatePackage(otherPackageId, "1.0.0", new[]
        {
            (env.PluginAssemblyPath, $"lib/{PackageTfm}/DynamicPlugin.dll"),
            (env.ProbeConfigFile, $"lib/{PackageTfm}/DynamicProbePlugin.json")
        });

        // 预热 DynamicPlugin 缓存后移除其源包：该条目命中缓存；其它条目仍需回退安装
        await PopulateCacheAsync(env, env.CreateEntry());
        File.Delete(Path.Combine(env.SourceDirectory, $"{PackageId}.1.0.0.nupkg"));

        var cachedEntry = env.CreateEntry();
        var uncachedEntry = env.CreateEntry(ProbePluginName, otherPackageId, "1.0.0");
        var disabledEntry = env.CreateEntry("DisabledSetup", "Disabled.Plugin", "1.0.0");
        disabledEntry.Enabled = false;

        var manager = new PluginPackageManager(
            BuildPackageConfiguration(cachedEntry, uncachedEntry, disabledEntry));
        var loaded = await manager.LoadConfiguredPackagesAsync();

        Assert.Equal(2, loaded.Count);
        Assert.Equal(2, manager.Plugins.Count);

        var cachedHandle = loaded.Single(h => h.Package.PackageId == PackageId);
        var uncachedHandle = loaded.Single(h => h.Package.PackageId == otherPackageId);
        Assert.True(cachedHandle.IsLoaded);
        Assert.True(uncachedHandle.IsLoaded);
        Assert.Same(cachedHandle, manager.Find(PackageId));
        Assert.Same(uncachedHandle, manager.Find(otherPackageId));
        Assert.Null(manager.Find("Disabled.Plugin"));
        Assert.Equal("DynamicProbe:mixed-cached", cachedHandle.GetService<IGreetingPlugin>()?.Greet("mixed-cached"));
        Assert.Equal("DynamicProbe:mixed-installed", uncachedHandle.GetService<IGreetingPlugin>()?.Greet("mixed-installed"));
        Assert.EndsWith(
            "dynamicplugin/1.0.0/lib/net6.0/DynamicPlugin.dll",
            cachedHandle.Package.PackagePath.Replace('\\', '/'));
        Assert.EndsWith(
            "other.plugin/1.0.0/lib/net6.0/DynamicPlugin.dll",
            uncachedHandle.Package.PackagePath.Replace('\\', '/'));
        Assert.True(File.Exists(Path.Combine(
            env.PackageCache, "other.plugin", "1.0.0", "lib", PackageTfm, "DynamicPlugin.dll")));

        await manager.DisposeAsync();
    }

    [Fact]
    public void PluginPackageEntry_ForceReinstall_DefaultsToFalse()
    {
        Assert.False(new PluginPackageEntry().ForceReinstall);
    }

    [Fact]
    public async Task TryLoadCachedPackageAsync_ForceReinstallFalse_ReusesCache()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        await PopulateCacheAsync(env, env.CreateEntry());
        Directory.Delete(env.SourceDirectory, recursive: true);

        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry();
        Assert.False(entry.ForceReinstall);

        var handle = await manager.TryLoadCachedPackageAsync(entry);

        Assert.NotNull(handle);
        Assert.True(handle!.IsLoaded);
        Assert.Equal("DynamicProbe:cached-false", handle.GetService<IGreetingPlugin>()?.Greet("cached-false"));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_ForceReinstallTrue_WithExistingCache_ReextractsAndInstalls()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        await PopulateCacheAsync(env, env.CreateEntry());

        // 缓存标记为已安装但入口程序集被破坏：复用缓存会跳过解压并失败
        var cachedDll = Path.Combine(
            env.PackageCache, "dynamicplugin", "1.0.0", "lib", PackageTfm, "DynamicPlugin.dll");
        Assert.True(File.Exists(cachedDll));
        File.Delete(cachedDll);

        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry();
        entry.ForceReinstall = true;

        var handle = await manager.LoadPackageAsync(entry);

        Assert.True(handle.IsLoaded);
        Assert.True(File.Exists(cachedDll));
        Assert.Equal("DynamicProbe:forced", handle.GetService<IGreetingPlugin>()?.Greet("forced"));
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task TryLoadCachedPackageAsync_ForceReinstallTrue_ReturnsNullEvenWithCache()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        await PopulateCacheAsync(env, env.CreateEntry());

        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry();
        entry.ForceReinstall = true;

        Assert.Null(await manager.TryLoadCachedPackageAsync(entry));
        Assert.Empty(manager.Plugins);
        Assert.Null(manager.Find(PackageId));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadConfiguredPackagesAsync_ForceReinstallTrue_ReinstallsInsteadOfCachedLoad()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var cachedEntry = env.CreateEntry();
        await PopulateCacheAsync(env, cachedEntry);

        // 篡改缓存中的已安装配置使缓存加载失败；强制重装应从源包重新解压覆盖
        env.OverwriteInstalledProbeConfig(throwAt: "Install");

        var entry = env.CreateEntry();
        entry.ForceReinstall = true;
        var manager = new PluginPackageManager(BuildPackageConfiguration(entry));
        var loaded = await manager.LoadConfiguredPackagesAsync();

        var handle = Assert.Single(loaded);
        Assert.True(handle.IsLoaded);
        Assert.Equal("DynamicProbe:configured-force", handle.GetService<IGreetingPlugin>()?.Greet("configured-force"));
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_ForceReinstallTrue_WithoutCache_InstallsNormally()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        Assert.False(Directory.Exists(env.PackageCache));

        var manager = new PluginPackageManager(new ConfigurationBuilder().Build());
        var entry = env.CreateEntry();
        entry.ForceReinstall = true;

        var handle = await manager.LoadPackageAsync(entry);

        Assert.True(handle.IsLoaded);
        Assert.Equal("DynamicProbe:forced-fresh", handle.GetService<IGreetingPlugin>()?.Greet("forced-fresh"));
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));
        var resolver = new VersionFolderPathResolver(env.PackageCache);
        Assert.True(File.Exists(resolver.GetNupkgMetadataPath(PackageId, NuGetVersion.Parse("1.0.0"))));
        Assert.True(File.Exists(Path.Combine(
            env.PackageCache, "dynamicplugin", "1.0.0", "lib", PackageTfm, "DynamicPlugin.dll")));

        await manager.DisposeAsync();
    }

    [Fact]
    public void PluginPackageEntry_ReuseHostContainer_DefaultsToTrue()
    {
        Assert.True(new PluginPackageEntry().ReuseHostContainer);
    }

    [Fact]
    public async Task LoadPackageAsync_ReuseHostContainerDefault_RegistersServicesAndConfigurationIntoHostCollection()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var hostConfiguration = BuildHostConfiguration("embedded-host");
        var hostServices = new ServiceCollection();
        var manager = new PluginPackageManager(
            hostConfiguration,
            hostServices: hostServices);
        var entry = env.CreateEntry();
        Assert.True(entry.ReuseHostContainer);

        var handle = await manager.LoadPackageAsync(entry);

        Assert.True(handle.IsLoaded);
        Assert.Contains(hostServices, d => d.ServiceType == typeof(IGreetingPlugin));
        var resolvedConfiguration = handle.GetService<IConfiguration>();
        Assert.NotNull(resolvedConfiguration);
        Assert.NotSame(hostConfiguration, resolvedConfiguration);
        var configurationDescriptor = hostServices.Single(d => d.ServiceType == typeof(IConfiguration));
        Assert.Same(resolvedConfiguration, configurationDescriptor.ImplementationInstance);
        Assert.Contains(hostServices, d => d.ServiceType == typeof(IPluginInfo));
        Assert.Equal("DynamicProbe:embedded", handle.GetService<IGreetingPlugin>()?.Greet("embedded"));
        Assert.Equal("embedded-host", resolvedConfiguration!["Host:Name"]);
        Assert.NotNull(resolvedConfiguration["DynamicProbe:ProbeFile"]);
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_ReuseHostContainerFalse_RegistersIntoIsolatedCollection()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var hostConfiguration = BuildHostConfiguration("isolated-host");
        var hostServices = new ServiceCollection();
        var manager = new PluginPackageManager(
            hostConfiguration,
            hostServices: hostServices);
        var entry = env.CreateEntry();
        entry.ReuseHostContainer = false;

        var handle = await manager.LoadPackageAsync(entry);

        Assert.True(handle.IsLoaded);
        Assert.Empty(hostServices);
        Assert.Equal("DynamicProbe:isolated", handle.GetService<IGreetingPlugin>()?.Greet("isolated"));
        var resolvedConfiguration = handle.GetService<IConfiguration>();
        Assert.NotNull(resolvedConfiguration);
        Assert.NotSame(hostConfiguration, resolvedConfiguration);
        Assert.NotNull(resolvedConfiguration!["DynamicProbe:ProbeFile"]);
        Assert.Equal("isolated-host", resolvedConfiguration["Host:Name"]);
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_ReuseHostContainerTrueWithoutHostCollection_FallsBackToIsolatedCollection()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var hostConfiguration = BuildHostConfiguration("fallback-host");
        var manager = new PluginPackageManager(hostConfiguration);
        var entry = env.CreateEntry();
        Assert.True(entry.ReuseHostContainer);

        var handle = await manager.LoadPackageAsync(entry);

        Assert.True(handle.IsLoaded);
        Assert.Equal("DynamicProbe:fallback-host", handle.GetService<IGreetingPlugin>()?.Greet("fallback-host"));
        var resolvedConfiguration = handle.GetService<IConfiguration>();
        Assert.NotNull(resolvedConfiguration);
        Assert.NotSame(hostConfiguration, resolvedConfiguration);
        Assert.NotNull(resolvedConfiguration!["DynamicProbe:ProbeFile"]);
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task AddPluginRuntime_DefaultReuseHostContainer_RegistersPluginServicesIntoHostCollection()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPluginRuntime(configuration);

        using var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<IPluginPackageManager>();
        var entry = env.CreateEntry();

        var handle = await manager.LoadPackageAsync(entry);

        Assert.True(handle.IsLoaded);
        Assert.Contains(services, d => d.ServiceType == typeof(IGreetingPlugin));
        Assert.Contains(services, d => d.ServiceType == typeof(IPluginInfo));
        Assert.Equal("DynamicProbe:runtime", handle.GetService<IGreetingPlugin>()?.Greet("runtime"));
        var resolvedConfiguration = handle.GetService<IConfiguration>();
        Assert.NotNull(resolvedConfiguration);
        Assert.NotSame(configuration, resolvedConfiguration);
        Assert.NotNull(resolvedConfiguration!["DynamicProbe:ProbeFile"]);
        var configurationDescriptor = services.Single(d => d.ServiceType == typeof(IConfiguration));
        Assert.Same(resolvedConfiguration, configurationDescriptor.ImplementationInstance);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_ReuseHostContainerTrue_ReplacesExistingHostConfigurationRegistration()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var managerConfiguration = BuildHostConfiguration("manager-host");
        var hostRegisteredConfiguration = BuildHostConfiguration("di-host");
        var hostServices = new ServiceCollection();
        hostServices.AddSingleton<IConfiguration>(hostRegisteredConfiguration);
        var manager = new PluginPackageManager(managerConfiguration, hostServices: hostServices);

        var handle = await manager.LoadPackageAsync(env.CreateEntry());

        var configurationDescriptor = Assert.Single(hostServices, d => d.ServiceType == typeof(IConfiguration));
        Assert.NotSame(hostRegisteredConfiguration, configurationDescriptor.ImplementationInstance);
        var resolvedConfiguration = handle.GetService<IConfiguration>();
        Assert.Same(configurationDescriptor.ImplementationInstance, resolvedConfiguration);
        Assert.NotSame(hostRegisteredConfiguration, resolvedConfiguration);
        Assert.Equal("manager-host", resolvedConfiguration?["Host:Name"]);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadPackageAsync_ReuseHostContainerTrue_PluginConfigurationOverridesHostAndUpdatesDependencyInjection()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var hostProbeFile = probeFile + ".host";
        var hostConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Host:Name"] = "override-host",
                ["DynamicProbe:ProbeFile"] = hostProbeFile
            })
            .Build();
        var hostServices = new ServiceCollection();
        hostServices.AddSingleton<IConfiguration>(hostConfiguration);
        var manager = new PluginPackageManager(hostConfiguration, hostServices: hostServices);

        var entry = env.CreateEntry();
        Assert.True(entry.ReuseHostContainer);
        var handle = await manager.LoadPackageAsync(entry);

        Assert.True(handle.IsLoaded);
        var resolvedConfiguration = handle.GetService<IConfiguration>();
        Assert.NotNull(resolvedConfiguration);
        Assert.NotSame(hostConfiguration, resolvedConfiguration);
        // 插件配置覆盖同名宿主配置，宿主其余配置保留
        Assert.Equal(probeFile, resolvedConfiguration!["DynamicProbe:ProbeFile"]);
        Assert.Equal("override-host", resolvedConfiguration["Host:Name"]);
        // 宿主集合中的 IConfiguration 注册已更新为合并后的配置
        var configurationDescriptor = Assert.Single(hostServices, d => d.ServiceType == typeof(IConfiguration));
        Assert.Same(resolvedConfiguration, configurationDescriptor.ImplementationInstance);
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));

        using var hostProvider = hostServices.BuildServiceProvider();
        var providerConfiguration = hostProvider.GetRequiredService<IConfiguration>();
        Assert.Same(resolvedConfiguration, providerConfiguration);
        Assert.Equal(probeFile, providerConfiguration["DynamicProbe:ProbeFile"]);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task AddPluginRuntime_WithoutPreRegisteredConfiguration_EmbeddedPluginResolvesHostConfiguration()
    {
        using var env = new PackageTestEnvironment();
        env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var configuration = BuildHostConfiguration("runtime-host");
        var services = new ServiceCollection();
        services.AddPluginRuntime(configuration);

        using var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<IPluginPackageManager>();
        var handle = await manager.LoadPackageAsync(env.CreateEntry());

        var configurationDescriptor = Assert.Single(services, d => d.ServiceType == typeof(IConfiguration));
        var resolvedConfiguration = handle.GetService<IConfiguration>();
        Assert.NotNull(resolvedConfiguration);
        Assert.Same(resolvedConfiguration, configurationDescriptor.ImplementationInstance);
        Assert.NotSame(configuration, resolvedConfiguration);
        Assert.Equal("runtime-host", resolvedConfiguration!["Host:Name"]);
        Assert.NotNull(resolvedConfiguration["DynamicProbe:ProbeFile"]);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadConfiguredPackagesAsync_ReuseHostContainerFalse_LeavesHostCollectionUntouched()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var entry = env.CreateEntry();
        entry.ReuseHostContainer = false;
        var hostServices = new ServiceCollection();
        var manager = new PluginPackageManager(
            BuildPackageConfiguration(entry),
            hostServices: hostServices);

        var loaded = await manager.LoadConfiguredPackagesAsync();

        var handle = Assert.Single(loaded);
        Assert.True(handle.IsLoaded);
        Assert.Empty(hostServices);
        Assert.Equal("DynamicProbe:configured-isolated", handle.GetService<IGreetingPlugin>()?.Greet("configured-isolated"));
        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, ReadProbeStages(probeFile));

        await manager.DisposeAsync();
    }

    private static IConfiguration BuildHostConfiguration(string hostName)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Host:Name"] = hostName
            })
            .Build();
    }

    private static IConfiguration BuildPackageConfiguration(params PluginPackageEntry[] entries)
    {
        var values = new Dictionary<string, string?>();
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            var prefix = $"PluginPackageOptions:{i}";
            values[$"{prefix}:SetupItemName"] = entry.SetupItemName;
            values[$"{prefix}:PackageId"] = entry.PackageId;
            values[$"{prefix}:PackageVersion"] = entry.PackageVersion;
            values[$"{prefix}:PackageSource"] = entry.PackageSource;
            values[$"{prefix}:PackageCache"] = entry.PackageCache;
            values[$"{prefix}:TargetFramework"] = entry.TargetFramework;
            values[$"{prefix}:Enabled"] = entry.Enabled ? "true" : "false";
            values[$"{prefix}:ForceReinstall"] = entry.ForceReinstall ? "true" : "false";
            values[$"{prefix}:ReuseHostContainer"] = entry.ReuseHostContainer ? "true" : "false";
            if (!string.IsNullOrEmpty(entry.EntryAssembly))
                values[$"{prefix}:EntryAssembly"] = entry.EntryAssembly;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static async Task PopulateCacheAsync(PackageTestEnvironment env, PluginPackageEntry entry)
    {
        var installer = new NuGetPluginInstaller(new NuGetLoggerAdapter(null));
        await installer.InstallAsync(
            entry,
            NuGetPluginInstaller.ResolvePackageCache(entry),
            NuGetPluginInstaller.ResolveTargetFramework(entry.TargetFramework),
            CancellationToken.None);
    }

    private static string[] ReadProbeStages(string probeFile)
    {
        return File.ReadAllLines(probeFile)
            .Select(line => line.StartsWith("DynamicProbePluginSetup", StringComparison.Ordinal)
                            && line.Contains(" installed at:", StringComparison.Ordinal)
                ? "Install"
                : line)
            .ToArray();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (PluginHandle Handle, WeakReference WeakAssembly) LoadPackageAndCaptureWeakAssembly(
        PluginPackageManager manager, PluginPackageEntry entry)
    {
        var handle = manager.LoadPackageAsync(entry).GetAwaiter().GetResult();
        var service = handle.GetService<IGreetingPlugin>()!;
        var weakAssembly = new WeakReference(service.GetType().Assembly);
        return (handle, weakAssembly);
    }

    private static void CollectGarbage()
    {
        for (var i = 0; i < 10; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    private sealed class PackageTestEnvironment : IDisposable
    {
        private readonly string _root;
        private string? _probeFile;
        private string? _probeConfigPath;

        public PackageTestEnvironment()
        {
            _root = Path.Combine(Path.GetTempPath(), "InteVega.CBB.Plugin.PackageTests", Guid.NewGuid().ToString("N"));
            SourceDirectory = Path.Combine(_root, "source");
            PackageCache = Path.Combine(_root, "plugins-cache");
            Directory.CreateDirectory(SourceDirectory);
        }

        public string SourceDirectory { get; }

        public string PackageCache { get; }

        public string PluginAssemblyPath => Path.Combine(
            AppContext.BaseDirectory, "plugins", "DynamicPlugin", "DynamicPlugin.dll");

        public string LegacyPluginDirectory => Path.Combine(
            AppContext.BaseDirectory, "plugins", "DemoPlugin");

        public string ContractAssemblyPath => Path.Combine(AppContext.BaseDirectory, "DemoContract.dll");

        public string ProbeConfigFile => _probeConfigPath!;

        public string WriteProbeConfig(string? throwAt = null)
        {
            _probeFile = Path.Combine(_root, "probe.log");
            _probeConfigPath = Path.Combine(_root, "DynamicProbePlugin.json");
            File.WriteAllText(_probeConfigPath, BuildProbeConfigJson(throwAt));
            return _probeFile;
        }

        public string WriteRawProbeConfig(string json)
        {
            _probeFile = Path.Combine(_root, "probe.log");
            _probeConfigPath = Path.Combine(_root, "DynamicProbePlugin.json");
            File.WriteAllText(_probeConfigPath, json);
            return _probeFile;
        }

        public void OverwriteInstalledProbeConfig(string? throwAt = null, string? probeFile = null)
        {
            var installed = Path.Combine(
                PackageCache, PackageId.ToLowerInvariant(), "1.0.0", "lib", PackageTfm, "DynamicProbePlugin.json");
            Assert.True(File.Exists(installed), $"未找到已安装探针配置：{installed}");
            if (probeFile is not null)
                _probeFile = probeFile;
            File.WriteAllText(installed, BuildProbeConfigJson(throwAt));
        }

        private string BuildProbeConfigJson(string? throwAt)
        {
            return JsonSerializer.Serialize(new
            {
                DynamicProbe = new
                {
                    ProbeFile = _probeFile,
                    ThrowAt = throwAt
                }
            });
        }

        public void CreateContractPackages()
        {
            CreatePackage("DemoContract", "1.0.0", new[]
            {
                (ContractAssemblyPath, $"lib/{PackageTfm}/DemoContract.dll")
            });

            CreatePackage("DemoContract", "2.0.0", new[]
            {
                (ContractAssemblyPath, $"lib/{PackageTfm}/DemoContract.dll")
            });
        }

        public void CreatePluginPackage(
            string version = "1.0.0",
            bool includeProbeConfig = true,
            string? description = null)
        {
            var files = new List<(string SourcePath, string TargetPath)>
            {
                (PluginAssemblyPath, $"lib/{PackageTfm}/DynamicPlugin.dll")
            };
            if (includeProbeConfig)
                files.Add((ProbeConfigFile, $"lib/{PackageTfm}/DynamicProbePlugin.json"));

            if (description is null)
            {
                CreatePackage(
                    PackageId,
                    version,
                    files,
                    ("DemoContract", "1.0.0"));
            }
            else
            {
                CreatePackageWithDescription(
                    PackageId,
                    version,
                    files,
                    description,
                    ("DemoContract", "1.0.0"));
            }
        }

        public void ClearPluginPackageDescription()
        {
            var packagePath = Path.Combine(SourceDirectory, $"{PackageId}.1.0.0.nupkg");
            Assert.True(File.Exists(packagePath), $"未找到待修改的插件包：{packagePath}");

            using var archive = ZipFile.Open(packagePath, ZipArchiveMode.Update);
            var nuspecEntry = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
            var entryName = nuspecEntry.FullName;
            string nuspec;
            using (var reader = new StreamReader(nuspecEntry.Open()))
                nuspec = reader.ReadToEnd();

            nuspec = Regex.Replace(
                nuspec,
                "<description>.*?</description>",
                "<description></description>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);

            nuspecEntry.Delete();
            var replacement = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(replacement.Open());
            writer.Write(nuspec);
        }

        public void CreateLegacyPluginPackage()
        {
            var files = Directory.EnumerateFiles(LegacyPluginDirectory, "*", SearchOption.AllDirectories)
                .Where(path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                               || path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                .Select(path => (path, $"lib/{PackageTfm}/{Path.GetRelativePath(LegacyPluginDirectory, path).Replace('\\', '/')}"))
                .ToList();

            CreatePackage("DemoPlugin", "1.0.0", files);
        }

        public PluginPackageEntry CreateEntry(
            string pluginName = ProbePluginName,
            string packageId = PackageId,
            string packageVersion = "1.0.0")
        {
            return new PluginPackageEntry
            {
                SetupItemName = pluginName,
                PackageId = packageId,
                PackageVersion = packageVersion,
                PackageSource = SourceDirectory,
                PackageCache = PackageCache,
                TargetFramework = PackageTfm,
                Enabled = true
            };
        }

        public void CreatePackage(
            string id,
            string version,
            IEnumerable<(string SourcePath, string TargetPath)> files,
            params (string Id, string VersionRange)[] dependencies)
        {
            CreatePackageWithDescription(id, version, files, $"{id} test package", dependencies);
        }

        public void CreatePackageWithDescription(
            string id,
            string version,
            IEnumerable<(string SourcePath, string TargetPath)> files,
            string? description,
            params (string Id, string VersionRange)[] dependencies)
        {
            var builder = new PackageBuilder
            {
                Id = id,
                Version = NuGetVersion.Parse(version),
                Description = description ?? string.Empty
            };
            builder.Authors.Add("InteVega.CBB.Plugin.Tests");

            foreach (var (sourcePath, targetPath) in files)
            {
                builder.Files.Add(new PhysicalPackageFile
                {
                    SourcePath = sourcePath,
                    TargetPath = targetPath
                });
            }

            if (dependencies.Length > 0)
            {
                builder.DependencyGroups.Add(new PackageDependencyGroup(
                    NuGetFramework.ParseFolder(PackageTfm),
                    dependencies.Select(d => new PackageDependency(d.Id, VersionRange.Parse(d.VersionRange)))));
            }

            var packagePath = Path.Combine(SourceDirectory, $"{id}.{version}.nupkg");
            using var stream = File.Create(packagePath);
            builder.Save(stream);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_root))
                    Directory.Delete(_root, recursive: true);
            }
            catch
            {
                // 清理临时目录失败不影响测试结论
            }
        }
    }
}
