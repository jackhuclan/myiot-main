using DemoContract;
using VgAutoDrill.Infrastructure.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Xunit;

namespace UnitTest.VgAutoDrill.Infrastructure;

public partial class PluginPackageManagerTest
{
    [Fact]
    public void ReadEnabledEntries_ParsesConfigurationFile_AndFiltersDisabledEntries()
    {
        var configPath = WriteTempPackageConfigFile(new object[]
        {
            new Dictionary<string, object?>
            {
                ["SetupItemName"] = ProbePluginName,
                ["PackageId"] = PackageId,
                ["PackageVersion"] = "1.0.0",
                ["PackageSource"] = "packages",
                ["Enabled"] = true
            },
            new Dictionary<string, object?>
            {
                ["SetupItemName"] = "DisabledPluginSetup",
                ["PackageId"] = "Disabled.Package",
                ["PackageSource"] = "packages",
                ["Enabled"] = false
            },
            new Dictionary<string, object?>
            {
                ["SetupItemName"] = "MissingEnabledPluginSetup",
                ["PackageId"] = "Missing.Enabled",
                ["PackageSource"] = "packages"
            }
        });

        try
        {
            var configuration = new ConfigurationBuilder()
                .AddJsonFile(configPath, optional: false, reloadOnChange: false)
                .Build();

            var entries = PluginPackageLoader.ReadEnabledEntries(configuration);

            var entry = Assert.Single(entries);
            Assert.Equal(ProbePluginName, entry.SetupItemName);
            Assert.Equal(PackageId, entry.PackageId);
            Assert.Equal("1.0.0", entry.PackageVersion);
            Assert.True(entry.Enabled);

            var emptyEntries = PluginPackageLoader.ReadEnabledEntries(new ConfigurationBuilder().Build());
            Assert.Empty(emptyEntries);
        }
        finally
        {
            File.Delete(configPath);
        }
    }

    [Fact]
    public void AddPackages_ReadsConfigurationFile_RegistersServicesAndMergedConfigurationBeforeBuild()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var entry = env.CreateEntry();
        var configPath = WriteTempPackageConfigFile(
            new object[] { ToPackageOptionsJson(entry) },
            extraSections: new Dictionary<string, object?>
            {
                ["Host"] = new Dictionary<string, object?>
                {
                    ["Name"] = "json-host",
                    ["Keep"] = "keep-me"
                },
                ["DynamicProbe"] = new Dictionary<string, object?>
                {
                    ["ProbeFile"] = "host-value.log"
                }
            });

        try
        {
            var configuration = new ConfigurationBuilder()
                .AddJsonFile(configPath, optional: false, reloadOnChange: false)
                .Build();
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(configuration);

            var returned = services.AddPackages(configuration);

            Assert.Same(services, returned);
            // BuildServiceProvider() 之前即可见插件服务、插件信息与合并后配置
            Assert.Contains(services, d => d.ServiceType == typeof(IGreetingPlugin));
            Assert.Contains(services, d => d.ServiceType == typeof(IPluginInfo));
            var configurationDescriptor = Assert.Single(services, d => d.ServiceType == typeof(IConfiguration));
            Assert.NotSame(configuration, configurationDescriptor.ImplementationInstance);

            using var provider = services.BuildServiceProvider();
            var greeting = provider.GetRequiredService<IGreetingPlugin>();
            Assert.Equal($"DynamicProbe:add-packages (v{DynamicGreetingVersion})", greeting.Greet("add-packages"));
            Assert.NotNull(provider.GetRequiredService<IPluginInfo>());

            var resolvedConfiguration = provider.GetRequiredService<IConfiguration>();
            Assert.Same(configurationDescriptor.ImplementationInstance, resolvedConfiguration);
            Assert.Equal("json-host", resolvedConfiguration["Host:Name"]);
            Assert.Equal("keep-me", resolvedConfiguration["Host:Keep"]);
            Assert.Equal(probeFile, resolvedConfiguration["DynamicProbe:ProbeFile"]);

            // AddPackages 只做 BuildServiceProvider() 前的服务与配置注入，不触发 OnLoaded
            Assert.Equal(new[] { "Install" }, ReadProbeStages(probeFile));
        }
        finally
        {
            File.Delete(configPath);
        }
    }

    [Fact]
    public void AddPackages_MissingOrEmptyConfiguration_RegistersNoPluginServices()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();

        var returned = services.AddPackages(configuration);

        Assert.Same(services, returned);
        Assert.Contains(services, d => d.ServiceType == typeof(IPluginPackageManager));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IGreetingPlugin));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IPluginInfo));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IConfiguration));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(PreloadedPluginPackages));
    }

    [Fact]
    public void AddPackages_UsesRegisteredConfiguration_WhenConfigurationArgumentOmitted()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var configuration = BuildPackageConfiguration(env.CreateEntry());
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);

        services.AddPackages();

        using var provider = services.BuildServiceProvider();
        Assert.Equal($"DynamicProbe:registered (v{DynamicGreetingVersion})", provider.GetRequiredService<IGreetingPlugin>().Greet("registered"));
        var resolvedConfiguration = provider.GetRequiredService<IConfiguration>();
        Assert.NotSame(configuration, resolvedConfiguration);
        Assert.Equal(probeFile, resolvedConfiguration["DynamicProbe:ProbeFile"]);
    }

    [Fact]
    public void AddPackages_SkipsDisabledEntries_AndIsolatesSingleFailures()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var validEntry = env.CreateEntry();
        var missingPackageEntry = env.CreateEntry(ProbePluginName, "Not.Exists", "1.0.0");
        var invalidVersionEntry = env.CreateEntry(ProbePluginName, PackageId, "not-a-version");
        var disabledEntry = env.CreateEntry("DisabledSetup", "Disabled.Plugin", "1.0.0");
        disabledEntry.Enabled = false;

        var configuration = BuildPackageConfiguration(
            validEntry,
            missingPackageEntry,
            invalidVersionEntry,
            disabledEntry);
        var services = new ServiceCollection();

        var returned = services.AddPackages(configuration);

        Assert.Same(services, returned);
        Assert.Single(services, d => d.ServiceType == typeof(IGreetingPlugin));
        using var provider = services.BuildServiceProvider();
        Assert.Equal($"DynamicProbe:isolated-failure (v{DynamicGreetingVersion})", provider.GetRequiredService<IGreetingPlugin>().Greet("isolated-failure"));
        Assert.Equal(new[] { "Install" }, ReadProbeStages(probeFile));
    }

    [Fact]
    public void AddPackages_CacheHit_LoadsFromCacheWithoutPackageSource()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var cachedEntry = env.CreateEntry();
        PopulateCacheAsync(env, cachedEntry).GetAwaiter().GetResult();
        Directory.Delete(env.SourceDirectory, recursive: true);

        var services = new ServiceCollection();
        services.AddPackages(BuildPackageConfiguration(cachedEntry));

        using var provider = services.BuildServiceProvider();
        Assert.Equal($"DynamicProbe:cached-add-packages (v{DynamicGreetingVersion})", provider.GetRequiredService<IGreetingPlugin>().Greet("cached-add-packages"));
        var resolvedConfiguration = provider.GetRequiredService<IConfiguration>();
        Assert.NotNull(resolvedConfiguration["DynamicProbe:ProbeFile"]);
        Assert.Equal(new[] { "Install" }, ReadProbeStages(probeFile));
    }

    [Fact]
    public void AddPackages_CacheMissing_FallsBackToInstallAndLoad()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        Assert.False(Directory.Exists(env.PackageCache));

        var services = new ServiceCollection();
        services.AddPackages(BuildPackageConfiguration(env.CreateEntry()));

        using var provider = services.BuildServiceProvider();
        Assert.Equal($"DynamicProbe:fallback-add-packages (v{DynamicGreetingVersion})", provider.GetRequiredService<IGreetingPlugin>().Greet("fallback-add-packages"));
        Assert.Equal(new[] { "Install" }, ReadProbeStages(probeFile));
        Assert.True(File.Exists(Path.Combine(
            env.PackageCache, "dynamicplugin", "1.0.0", "lib", PackageTfm, "DynamicPlugin.dll")));
    }

    [Fact]
    public void AddPackages_ForceReinstallTrue_ReinstallsInsteadOfCachedLoad()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var cachedEntry = env.CreateEntry();
        PopulateCacheAsync(env, cachedEntry).GetAwaiter().GetResult();
        env.OverwriteInstalledProbeConfig(throwAt: "Install");

        var entry = env.CreateEntry();
        entry.ForceReinstall = true;
        var services = new ServiceCollection();
        services.AddPackages(BuildPackageConfiguration(entry));

        using var provider = services.BuildServiceProvider();
        Assert.Equal($"DynamicProbe:force-add-packages (v{DynamicGreetingVersion})", provider.GetRequiredService<IGreetingPlugin>().Greet("force-add-packages"));
        Assert.Equal(new[] { "Install" }, ReadProbeStages(probeFile));
    }

    [Fact]
    public void AddPackages_IsIdempotent_WhenCalledTwice()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var configuration = BuildPackageConfiguration(env.CreateEntry());
        var services = new ServiceCollection();

        services.AddPackages(configuration);
        var descriptorCountAfterFirstCall = services.Count;
        services.AddPackages(configuration);

        Assert.Equal(descriptorCountAfterFirstCall, services.Count);
        Assert.Single(services, d => d.ServiceType == typeof(IGreetingPlugin));
        using var provider = services.BuildServiceProvider();
        Assert.Equal($"DynamicProbe:idempotent (v{DynamicGreetingVersion})", provider.GetRequiredService<IGreetingPlugin>().Greet("idempotent"));
        Assert.Equal(new[] { "Install" }, ReadProbeStages(probeFile));
    }

    [Fact]
    public async Task LoadPackageAsync_InitializesHandleConfiguration_WithMergedPluginConfiguration()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();

        var hostConfiguration = BuildHostConfiguration("handle-config-host");
        var manager = new PluginPackageManager(hostConfiguration);

        var handle = await manager.LoadPackageAsync(env.CreateEntry());

        Assert.True(handle.IsLoaded);
        Assert.NotNull(handle.Configuration);
        Assert.NotSame(hostConfiguration, handle.Configuration);
        Assert.Same(handle.GetService<IConfiguration>(), handle.Configuration);
        Assert.Equal("handle-config-host", handle.Configuration["Host:Name"]);
        Assert.Equal(probeFile, handle.Configuration["DynamicProbe:ProbeFile"]);

        await manager.DisposeAsync();
    }

    [Fact]
    public void PluginHandle_Configuration_InternalSetterVisibilityIsExpected()
    {
        var property = typeof(PluginHandle).GetProperty(nameof(PluginHandle.Configuration));

        Assert.NotNull(property);
        Assert.Equal(typeof(IConfiguration), property!.PropertyType);
        Assert.NotNull(property.GetGetMethod(nonPublic: false));
        Assert.Null(property.GetSetMethod(nonPublic: false));

        var setter = property.GetSetMethod(nonPublic: true);
        Assert.NotNull(setter);
        Assert.False(setter!.IsPublic);
        Assert.True(setter.IsAssembly);

        // 测试程序集通过 InternalsVisibleTo 可访问 internal setter
        var handle = new PluginHandle(new PluginPackageEntry());
        var configuration = new ConfigurationBuilder().Build();
        handle.Configuration = configuration;
        Assert.Same(configuration, handle.Configuration);
    }

    [Fact]
    public void PluginHandle_Configuration_DefaultsToNullWhenNotExplicitlyAssigned()
    {
        var handle = new PluginHandle(new PluginPackageEntry());

        Assert.False(handle.IsLoaded);
        Assert.Null(handle.Services);
        Assert.Null(handle.Configuration);
    }

    [Fact]
    public async Task AddPackages_ThenAddPluginRuntime_ConfiguredBatchLoadSkipsPreloadedPackages()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var configuration = BuildPackageConfiguration(env.CreateEntry());

        var services = new ServiceCollection();
        services.AddPackages(configuration);
        services.AddPluginRuntime(configuration);

        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetRequiredService<IGreetingPlugin>());
        var manager = provider.GetRequiredService<IPluginPackageManager>();

        var loaded = await manager.LoadConfiguredPackagesAsync();

        Assert.Empty(loaded);
        Assert.Empty(manager.Plugins);
        Assert.Equal(new[] { "Install" }, ReadProbeStages(probeFile));
    }

    [Fact]
    public async Task AddPackages_AndLoadConfiguredPackagesAsync_ShareConfigurationAndRegistrationBehavior()
    {
        using var env = new PackageTestEnvironment();
        var probeFile = env.WriteProbeConfig();
        env.CreateContractPackages();
        env.CreatePluginPackage();
        var configuration = BuildPackageConfiguration(env.CreateEntry());

        var services = new ServiceCollection();
        services.AddPackages(configuration);
        using var hostProvider = services.BuildServiceProvider();
        var hostGreeting = hostProvider.GetRequiredService<IGreetingPlugin>();
        var hostConfiguration = hostProvider.GetRequiredService<IConfiguration>();

        var manager = new PluginPackageManager(configuration);
        var handle = Assert.Single(await manager.LoadConfiguredPackagesAsync());

        var pluginGreeting = handle.GetService<IGreetingPlugin>();
        var pluginConfiguration = handle.GetService<IConfiguration>();
        Assert.NotNull(pluginGreeting);
        Assert.NotNull(pluginConfiguration);
        Assert.Equal(hostGreeting.Greet("shared"), pluginGreeting!.Greet("shared"));
        Assert.Equal(hostConfiguration["DynamicProbe:ProbeFile"], pluginConfiguration!["DynamicProbe:ProbeFile"]);
        Assert.Equal(probeFile, pluginConfiguration["DynamicProbe:ProbeFile"]);

        await manager.DisposeAsync();
    }

    private static string WriteTempPackageConfigFile(
        object[] packageOptions,
        IDictionary<string, object?>? extraSections = null)
    {
        var root = new Dictionary<string, object?>();
        if (extraSections is not null)
        {
            foreach (var pair in extraSections)
                root[pair.Key] = pair.Value;
        }

        root[nameof(PluginPackageOptions)] = packageOptions;
        var path = Path.Combine(Path.GetTempPath(), $"intevega-plugin-config-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(root));
        return path;
    }

    private static Dictionary<string, object?> ToPackageOptionsJson(PluginPackageEntry entry)
    {
        return new Dictionary<string, object?>
        {
            ["SetupItemName"] = entry.SetupItemName,
            ["PackageId"] = entry.PackageId,
            ["PackageVersion"] = entry.PackageVersion,
            ["PackageSource"] = entry.PackageSource,
            ["PackageCache"] = entry.PackageCache,
            ["EntryAssembly"] = entry.EntryAssembly,
            ["TargetFramework"] = entry.TargetFramework,
            ["Enabled"] = entry.Enabled,
            ["ForceReinstall"] = entry.ForceReinstall
        };
    }
}
