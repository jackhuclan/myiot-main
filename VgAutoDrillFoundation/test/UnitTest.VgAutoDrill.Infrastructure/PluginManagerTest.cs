using System.Runtime.CompilerServices;
using System.Text.Json;
using DemoContract;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VgAutoDrill.Infrastructure.Plugin;
using Xunit;

namespace UnitTest.VgAutoDrill.Infrastructure;

public class PluginManagerTest
{
    private const string LegacyPluginName = "DemoPluginSetup";
    private const string ProbePluginName = "DynamicProbePluginSetup";
    private const string LegacyGreeting =
        "[Extra] 你好，这是通过配置文件注入的插件, Tester! (by DemoPlugin) [ExtraConfig] (enabled)";

    [Fact]
    public async Task Load_LegacyPluginWithoutDynamicInterface_WorksInIsolatedContainer()
    {
        using var dir = new TempPluginDirectory();
        dir.CopyLegacyPlugin();

        var manager = new PluginManager(new ConfigurationBuilder().Build());
        var entry = CreateEntry(dir.Path, "DemoPlugin.dll", LegacyPluginName);

        var handle = manager.Load(entry);

        Assert.True(handle.IsLoaded);
        Assert.Same(handle, manager.Find(LegacyPluginName));
        Assert.Contains(handle, manager.Plugins);

        // 旧插件只实现 IPluginSetupItem，也能以 Dynamic 模式加载；
        // 共享契约类型身份一致，Options 从插件目录 JSON 绑定成功
        var greeting = handle.GetService<IGreetingPlugin>();
        Assert.NotNull(greeting);
        Assert.Equal(LegacyGreeting, greeting!.Greet("Tester"));
        Assert.Same(greeting, handle.GetService<IGreetingPlugin>());
        Assert.Same(greeting, manager.GetService<IGreetingPlugin>(LegacyPluginName));

        Assert.True(await manager.UnloadAsync(LegacyPluginName));
        Assert.False(handle.IsLoaded);
        Assert.Null(handle.Services);
        Assert.Null(handle.GetService<IGreetingPlugin>());
        Assert.Null(manager.Find(LegacyPluginName));
        Assert.False(await manager.UnloadAsync(LegacyPluginName));
    }

    [Fact]
    public void Load_RejectsInvalidEntries()
    {
        using var dir = new TempPluginDirectory();
        dir.CopyLegacyPlugin();
        var manager = new PluginManager(new ConfigurationBuilder().Build());

        var staticEntry = CreateEntry(dir.Path, "DemoPlugin.dll", LegacyPluginName);
        staticEntry.LoadMode = PluginLoadMode.Static;
        Assert.Throws<InvalidOperationException>(() => manager.Load(staticEntry));

        var disabledEntry = CreateEntry(dir.Path, "DemoPlugin.dll", LegacyPluginName);
        disabledEntry.Enabled = false;
        Assert.Throws<InvalidOperationException>(() => manager.Load(disabledEntry));

        var missingFileEntry = CreateEntry(dir.Path, "NotExists.dll", LegacyPluginName);
        Assert.Throws<FileNotFoundException>(() => manager.Load(missingFileEntry));

        var wrongNameEntry = CreateEntry(dir.Path, "DemoPlugin.dll", "NoSuchSetup");
        Assert.Throws<InvalidOperationException>(() => manager.Load(wrongNameEntry));

        // 第一次成功加载后，重复加载同名插件被拒绝
        var validEntry = CreateEntry(dir.Path, "DemoPlugin.dll", LegacyPluginName);
        manager.Load(validEntry);
        Assert.Throws<InvalidOperationException>(() => manager.Load(validEntry));

        manager.Dispose();
    }

    [Fact]
    public async Task Unload_ReleasesCollectibleLoadContext()
    {
        using var dir = new TempPluginDirectory();
        dir.CopyLegacyPlugin();
        var manager = new PluginManager(new ConfigurationBuilder().Build());
        var entry = CreateEntry(dir.Path, "DemoPlugin.dll", LegacyPluginName);

        var (handle, weakAssembly) = LoadAndCaptureWeakAssembly(manager, entry);
        Assert.True(weakAssembly.IsAlive);

        Assert.True(await manager.UnloadAsync(LegacyPluginName));
        Assert.False(handle.IsLoaded);

        CollectGarbage();
        Assert.False(weakAssembly.IsAlive, "插件程序集仍被引用，可回收加载上下文未卸载。");

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task ProbePlugin_InvokesDynamicLifecycleHooksInOrder()
    {
        using var dir = new TempPluginDirectory();
        dir.CopyProbePlugin();
        var probeFile = dir.WriteProbeConfig();
        var manager = new PluginManager(new ConfigurationBuilder().Build());
        var entry = CreateEntry(dir.Path, "DynamicPlugin.dll", ProbePluginName);

        var handle = manager.Load(entry);
        var greeting = handle.GetService<IGreetingPlugin>();
        Assert.NotNull(greeting);
        Assert.Equal("DynamicProbe:abc", greeting!.Greet("abc"));

        // 插件信息契约可从独立容器解析
        var info = handle.GetService<IPluginInfo>();
        Assert.NotNull(info);
        Assert.Contains("示例插件", info!.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(info.Version));
        Assert.False(string.IsNullOrWhiteSpace(info.Description));

        Assert.Equal(new[] { "Install", "OnLoaded:DynamicProbe:loaded" }, File.ReadAllLines(probeFile));

        Assert.True(await manager.UnloadAsync(ProbePluginName));
        Assert.Equal(
            new[] { "Install", "OnLoaded:DynamicProbe:loaded", "OnUnloading" },
            File.ReadAllLines(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task Reload_UnloadsOldContextAndLoadsFreshInstance()
    {
        using var dir = new TempPluginDirectory();
        dir.CopyProbePlugin();
        var probeFile = dir.WriteProbeConfig();
        var manager = new PluginManager(new ConfigurationBuilder().Build());
        var entry = CreateEntry(dir.Path, "DynamicPlugin.dll", ProbePluginName);

        var first = manager.Load(entry);
        var firstService = first.GetService<IGreetingPlugin>();

        var second = await manager.ReloadAsync(ProbePluginName);
        var secondService = second.GetService<IGreetingPlugin>();

        Assert.False(first.IsLoaded);
        Assert.Null(first.Services);
        Assert.True(second.IsLoaded);
        Assert.NotSame(first, second);
        Assert.NotNull(firstService);
        Assert.NotNull(secondService);
        Assert.NotSame(firstService, secondService);
        Assert.Same(second, manager.Find(ProbePluginName));
        Assert.Equal(
            new[]
            {
                "Install", "OnLoaded:DynamicProbe:loaded",
                "OnUnloading",
                "Install", "OnLoaded:DynamicProbe:loaded"
            },
            File.ReadAllLines(probeFile));

        await manager.UnloadAsync(ProbePluginName);
        await manager.DisposeAsync();
    }

    [Fact]
    public async Task InstallFailure_DoesNotRegisterPlugin_AndAllowsRetry()
    {
        using var dir = new TempPluginDirectory();
        dir.CopyProbePlugin();
        var probeFile = dir.WriteProbeConfig(throwAt: "Install");
        var manager = new PluginManager(new ConfigurationBuilder().Build());
        var entry = CreateEntry(dir.Path, "DynamicPlugin.dll", ProbePluginName);

        Assert.Throws<InvalidOperationException>(() => manager.Load(entry));
        Assert.Empty(manager.Plugins);
        Assert.Null(manager.Find(ProbePluginName));
        Assert.Equal(new[] { "Install" }, File.ReadAllLines(probeFile));

        // 修复配置后可重新加载，证明失败加载未残留占用同名插件或半初始化的容器
        dir.WriteProbeConfig();
        var handle = manager.Load(entry);
        Assert.True(handle.IsLoaded);
        Assert.Equal(new[] { "Install", "Install", "OnLoaded:DynamicProbe:loaded" }, File.ReadAllLines(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task OnLoadedFailure_RollsBackUnloadingHook_AndReleasesPlugin()
    {
        using var dir = new TempPluginDirectory();
        dir.CopyProbePlugin();
        var probeFile = dir.WriteProbeConfig(throwAt: "OnLoaded");
        var manager = new PluginManager(new ConfigurationBuilder().Build());
        var entry = CreateEntry(dir.Path, "DynamicPlugin.dll", ProbePluginName);

        Assert.Throws<InvalidOperationException>(() => manager.Load(entry));
        Assert.Empty(manager.Plugins);
        Assert.Null(manager.Find(ProbePluginName));
        // OnLoaded 失败时回滚调用 OnUnloading，释放已创建的外部资源
        Assert.Equal(
            new[] { "Install", "OnLoaded:DynamicProbe:loaded", "OnUnloading" },
            File.ReadAllLines(probeFile));

        // 回滚后管理器仍可正常加载同一插件
        dir.WriteProbeConfig();
        var handle = manager.Load(entry);
        Assert.True(handle.IsLoaded);
        Assert.Same(handle, manager.Find(ProbePluginName));
        Assert.Equal(
            new[]
            {
                "Install", "OnLoaded:DynamicProbe:loaded", "OnUnloading",
                "Install", "OnLoaded:DynamicProbe:loaded"
            },
            File.ReadAllLines(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task UnloadCallbackThrows_StillReleasesPluginAndReturnsTrue()
    {
        using var dir = new TempPluginDirectory();
        dir.CopyProbePlugin();
        var probeFile = dir.WriteProbeConfig(throwAt: "OnUnloading");
        var manager = new PluginManager(new ConfigurationBuilder().Build());
        var entry = CreateEntry(dir.Path, "DynamicPlugin.dll", ProbePluginName);

        var handle = manager.Load(entry);
        Assert.True(await manager.UnloadAsync(ProbePluginName));

        Assert.False(handle.IsLoaded);
        Assert.Null(handle.Services);
        Assert.Null(manager.Find(ProbePluginName));
        Assert.Empty(manager.Plugins);
        Assert.Equal(
            new[] { "Install", "OnLoaded:DynamicProbe:loaded", "OnUnloading" },
            File.ReadAllLines(probeFile));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadConfiguredPlugins_IsolatesSingleFailures_AndRespectsEnableAndModeRules()
    {
        using var dir = new TempPluginDirectory();
        dir.CopyLegacyPlugin();
        dir.CopyProbePlugin();
        dir.WriteProbeConfig();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                // 合法动态插件
                ["PluginSetupOptions:0:Enabled"] = "true",
                ["PluginSetupOptions:0:LoadMode"] = "Dynamic",
                ["PluginSetupOptions:0:PluginDirectory"] = dir.Path,
                ["PluginSetupOptions:0:AssemblyFileName"] = "DemoPlugin.dll",
                ["PluginSetupOptions:0:PluginName"] = LegacyPluginName,

                // 程序集文件缺失：失败被隔离
                ["PluginSetupOptions:1:Enabled"] = "true",
                ["PluginSetupOptions:1:LoadMode"] = "Dynamic",
                ["PluginSetupOptions:1:PluginDirectory"] = dir.Path,
                ["PluginSetupOptions:1:AssemblyFileName"] = "NotExists.dll",
                ["PluginSetupOptions:1:PluginName"] = "MissingFileSetup",

                // 程序集中不存在声明的安装类：失败被隔离
                ["PluginSetupOptions:2:Enabled"] = "true",
                ["PluginSetupOptions:2:LoadMode"] = "Dynamic",
                ["PluginSetupOptions:2:PluginDirectory"] = dir.Path,
                ["PluginSetupOptions:2:AssemblyFileName"] = "DynamicPlugin.dll",
                ["PluginSetupOptions:2:PluginName"] = "NoSuchSetup",

                // Enabled=false：不加载
                ["PluginSetupOptions:3:Enabled"] = "false",
                ["PluginSetupOptions:3:LoadMode"] = "Dynamic",
                ["PluginSetupOptions:3:PluginDirectory"] = dir.Path,
                ["PluginSetupOptions:3:AssemblyFileName"] = "DynamicPlugin.dll",
                ["PluginSetupOptions:3:PluginName"] = ProbePluginName,

                // LoadMode=Static：不由动态运行时加载
                ["PluginSetupOptions:4:Enabled"] = "true",
                ["PluginSetupOptions:4:LoadMode"] = "Static",
                ["PluginSetupOptions:4:PluginDirectory"] = dir.Path,
                ["PluginSetupOptions:4:AssemblyFileName"] = "DynamicPlugin.dll",
                ["PluginSetupOptions:4:PluginName"] = ProbePluginName
            })
            .Build();

        var manager = new PluginManager(configuration);
        var loaded = manager.LoadConfiguredPlugins();

        var handle = Assert.Single(loaded);
        Assert.Equal(LegacyPluginName, handle.PluginName);
        Assert.NotNull(handle.GetService<IGreetingPlugin>());
        Assert.Null(manager.Find("MissingFileSetup"));
        Assert.Null(manager.Find("NoSuchSetup"));
        Assert.Null(manager.Find(ProbePluginName));
        Assert.Null(manager.GetService<IGreetingPlugin>("NotLoadedPlugin"));

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task DisposedManager_RejectsFurtherOperations()
    {
        using var dir = new TempPluginDirectory();
        dir.CopyLegacyPlugin();
        var manager = new PluginManager(new ConfigurationBuilder().Build());
        var entry = CreateEntry(dir.Path, "DemoPlugin.dll", LegacyPluginName);

        manager.Load(entry);
        await manager.DisposeAsync();
        Assert.Empty(manager.Plugins);

        Assert.Throws<ObjectDisposedException>(() => manager.Load(entry));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => manager.UnloadAsync(LegacyPluginName));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => manager.ReloadAsync(LegacyPluginName));

        // 幂等释放
        await manager.DisposeAsync();
    }

    [Fact]
    public async Task Reload_UnknownPlugin_ThrowsInvalidOperation()
    {
        var manager = new PluginManager(new ConfigurationBuilder().Build());
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ReloadAsync("NotLoadedPlugin"));
        await manager.DisposeAsync();
    }

    [Fact]
    public async Task LoadConfiguredPlugins_LoadsOnlyEnabledDynamicEntries_AndIsIdempotent()
    {
        using var dir = new TempPluginDirectory();
        dir.CopyLegacyPlugin();
        dir.CopyProbePlugin();
        dir.WriteProbeConfig();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PluginSetupOptions:0:Enabled"] = "true",
                ["PluginSetupOptions:0:LoadMode"] = "Dynamic",
                ["PluginSetupOptions:0:PluginDirectory"] = dir.Path,
                ["PluginSetupOptions:0:AssemblyFileName"] = "DemoPlugin.dll",
                ["PluginSetupOptions:0:PluginName"] = LegacyPluginName,

                ["PluginSetupOptions:1:Enabled"] = "true",
                ["PluginSetupOptions:1:LoadMode"] = "Static",
                ["PluginSetupOptions:1:PluginDirectory"] = dir.Path,
                ["PluginSetupOptions:1:AssemblyFileName"] = "DemoPlugin.dll",
                ["PluginSetupOptions:1:PluginName"] = "StaticIgnoredSetup",

                ["PluginSetupOptions:2:Enabled"] = "false",
                ["PluginSetupOptions:2:LoadMode"] = "Dynamic",
                ["PluginSetupOptions:2:PluginDirectory"] = dir.Path,
                ["PluginSetupOptions:2:AssemblyFileName"] = "DynamicPlugin.dll",
                ["PluginSetupOptions:2:PluginName"] = ProbePluginName
            })
            .Build();

        // 验证字符串枚举绑定
        var bound = configuration.GetSection(nameof(PluginSetupOptions)).Get<PluginSetupOptions>();
        Assert.NotNull(bound);
        Assert.Equal(PluginLoadMode.Dynamic, bound![0].LoadMode);
        Assert.Equal(PluginLoadMode.Static, bound[1].LoadMode);

        var manager = new PluginManager(configuration);
        var loaded = manager.LoadConfiguredPlugins();

        var handle = Assert.Single(loaded);
        Assert.Equal(LegacyPluginName, handle.PluginName);
        Assert.Single(manager.Plugins);

        // 再次调用幂等，不重复加载
        Assert.Empty(manager.LoadConfiguredPlugins());
        Assert.Single(manager.Plugins);

        await manager.DisposeAsync();
        Assert.Empty(manager.Plugins);
    }

    [Fact]
    public async Task AddPluginRuntime_RegistersSingletonManager_AndDisposesWithProvider()
    {
        using var dir = new TempPluginDirectory();
        dir.CopyLegacyPlugin();
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPluginRuntime(configuration);

        var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<IPluginManager>();
        Assert.Same(manager, provider.GetRequiredService<IPluginManager>());

        var handle = manager.Load(CreateEntry(dir.Path, "DemoPlugin.dll", LegacyPluginName));
        Assert.NotNull(handle.GetService<IGreetingPlugin>());

        // 宿主容器释放时同步卸载动态插件，且同步 Dispose 不能抛异常
        await provider.DisposeAsync();
        Assert.False(handle.IsLoaded);
        Assert.Empty(manager.Plugins);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (PluginHandle Handle, WeakReference WeakAssembly) LoadAndCaptureWeakAssembly(
        PluginManager manager, PluginEntry entry)
    {
        var handle = manager.Load(entry);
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

    private static PluginEntry CreateEntry(string directory, string assemblyFileName, string pluginName)
    {
        return new PluginEntry
        {
            Enabled = true,
            LoadMode = PluginLoadMode.Dynamic,
            PluginDirectory = directory,
            AssemblyFileName = assemblyFileName,
            PluginName = pluginName
        };
    }

    private sealed class TempPluginDirectory : IDisposable
    {
        public TempPluginDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "VgAutoDrill.Infrastructure.Plugin.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void CopyLegacyPlugin()
        {
            // DemoPlugin.dll 由 ProjectReference 部署在测试根目录；其配置 JSON 按插件目录布局部署在 plugins/DemoPlugin
            var pluginDll = System.IO.Path.Combine(AppContext.BaseDirectory, "DemoPlugin.dll");
            File.Copy(pluginDll, System.IO.Path.Combine(Path, "DemoPlugin.dll"), overwrite: true);

            var configDirectory = System.IO.Path.Combine(AppContext.BaseDirectory, "plugins", "DemoPlugin");
            if (Directory.Exists(configDirectory))
                CopyDirectory(configDirectory, Path);
        }

        public void CopyProbePlugin()
        {
            var source = System.IO.Path.Combine(
                AppContext.BaseDirectory, "plugins", "DynamicPlugin", "DynamicPlugin.dll");
            File.Copy(source, System.IO.Path.Combine(Path, "DynamicPlugin.dll"), overwrite: true);
        }

        public string WriteProbeConfig(string? throwAt = null)
        {
            var probeFile = System.IO.Path.Combine(Path, "probe.log");
            var json = JsonSerializer.Serialize(new
            {
                DynamicProbe = new
                {
                    ProbeFile = probeFile,
                    ThrowAt = throwAt
                }
            });
            File.WriteAllText(System.IO.Path.Combine(Path, "DynamicProbePlugin.json"), json);
            return probeFile;
        }

        private static void CopyDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(source))
            {
                File.Copy(file, System.IO.Path.Combine(target, System.IO.Path.GetFileName(file)), overwrite: true);
            }

            foreach (var subDirectory in Directory.GetDirectories(source))
            {
                CopyDirectory(subDirectory, System.IO.Path.Combine(target, System.IO.Path.GetFileName(subDirectory)));
            }
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
            }
            catch
            {
                // 清理临时目录失败不影响测试结论
            }
        }
    }
}
