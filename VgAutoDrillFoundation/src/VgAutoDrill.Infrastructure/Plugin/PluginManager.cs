using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace VgAutoDrill.Infrastructure.Plugin;

internal sealed class PluginManager : IPluginManager
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<PluginManager>? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, PluginHandle> _handles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DynamicPluginContext> _contexts = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _sync = new();
    private bool _disposed;

    public PluginManager(IConfiguration configuration, ILogger<PluginManager>? logger = null)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger;
    }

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

    public PluginHandle? Find(string pluginName)
    {
        if (string.IsNullOrWhiteSpace(pluginName)) return null;
        lock (_sync)
        {
            return _handles.TryGetValue(pluginName, out var handle) ? handle : null;
        }
    }

    public PluginHandle Load(PluginEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _gate.Wait();
        try
        {
            ThrowIfDisposed();
            return LoadCore(entry);
        }
        finally
        {
            _gate.Release();
        }
    }

    public IReadOnlyCollection<PluginHandle> LoadConfiguredPlugins()
    {
        var options = _configuration.GetSection(nameof(PluginSetupOptions)).Get<PluginSetupOptions>();
        if (options is null) return Array.Empty<PluginHandle>();

        var loaded = new List<PluginHandle>();
        foreach (var entry in options.Where(x => x.Enabled && x.LoadMode == PluginLoadMode.Dynamic))
        {
            lock (_sync)
            {
                if (_contexts.ContainsKey(entry.PluginName)) continue;
            }

            try
            {
                loaded.Add(Load(entry));
            }
            catch (Exception ex)
            {
                // 单个插件加载失败不影响其它插件和宿主启动
                _logger?.LogError(ex, "动态加载插件 {PluginName} 失败。", entry.PluginName);
            }
        }

        return loaded;
    }

    public async Task<bool> UnloadAsync(string pluginName)
    {
        if (string.IsNullOrWhiteSpace(pluginName)) return false;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            lock (_sync)
            {
                if (!_contexts.ContainsKey(pluginName)) return false;
            }

            await UnloadCoreAsync(pluginName).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PluginHandle> ReloadAsync(string pluginName)
    {
        if (string.IsNullOrWhiteSpace(pluginName))
            throw new ArgumentException("插件名称不能为空。", nameof(pluginName));

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();

            PluginEntry options;
            lock (_sync)
            {
                if (!_handles.TryGetValue(pluginName, out var oldHandle))
                    throw new InvalidOperationException($"插件 {pluginName} 尚未加载，无法重载。");
                options = oldHandle.Options;
            }

            await UnloadCoreAsync(pluginName).ConfigureAwait(false);
            return LoadCore(options);
        }
        finally
        {
            _gate.Release();
        }
    }

    public T? GetService<T>(string pluginName) where T : class
    {
        var handle = Find(pluginName);
        return handle?.GetService<T>();
    }

    private PluginHandle LoadCore(PluginEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.PluginName))
            throw new ArgumentException("PluginName 不能为空。", nameof(entry));
        if (!entry.Enabled)
            throw new InvalidOperationException($"插件 {entry.PluginName} 未启用（Enabled=false），不能动态加载。");
        if (entry.LoadMode != PluginLoadMode.Dynamic)
            throw new InvalidOperationException($"插件 {entry.PluginName} 未配置为动态加载模式（LoadMode=Dynamic）。");

        lock (_sync)
        {
            if (_contexts.ContainsKey(entry.PluginName))
                throw new InvalidOperationException($"插件 {entry.PluginName} 已加载，请先卸载或使用 ReloadAsync。");
        }

        var pluginPath = ResolvePluginPath(entry);
        if (!File.Exists(pluginPath))
            throw new FileNotFoundException($"未找到插件程序集：{pluginPath}", pluginPath);

        var loadContext = new DynamicPluginLoadContext(pluginPath);
        try
        {
            var assembly = loadContext.LoadFromAssemblyPath(pluginPath);
            var setupType = assembly.GetTypes()
                .FirstOrDefault(t => !t.IsAbstract
                                     && t.IsAssignableTo(typeof(IPluginSetupItem))
                                     && string.Equals(t.Name, entry.PluginName, StringComparison.Ordinal));

            if (setupType is null)
                throw new InvalidOperationException($"程序集 {pluginPath} 中未找到插件安装类 {entry.PluginName}。");

            var descriptor = new PluginSetupDescriptor(pluginPath, entry.PluginName, assembly, setupType, entry);
            var setup = descriptor.Create()
                        ?? throw new InvalidOperationException($"无法创建插件安装类实例：{entry.PluginName}。");

            var services = new ServiceCollection();
            var configBuilder = new ConfigurationBuilder();
            configBuilder.AddConfiguration(_configuration, true);

            setup.Install(services, configBuilder);

            var pluginConfiguration = configBuilder.Build();
            services.TryAddSingleton<IConfiguration>(pluginConfiguration);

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
                        _logger?.LogError(rollbackEx, "回滚插件 {PluginName} 的 OnLoaded 失败时，OnUnloading 抛出异常。", entry.PluginName);
                    }
                }

                provider.Dispose();
                _logger?.LogError(ex, "插件 {PluginName} 的 OnLoaded 回调失败，已回滚加载。", entry.PluginName);
                throw;
            }

            var context = new DynamicPluginContext(pluginPath, setup, provider, loadContext);
            var handle = new PluginHandle(entry, pluginPath)
            {
                IsLoaded = true,
                Services = provider
            };

            lock (_sync)
            {
                _contexts[entry.PluginName] = context;
                _handles[entry.PluginName] = handle;
            }

            _logger?.LogInformation("已动态加载插件 {PluginName}，路径：{PluginPath}。", entry.PluginName, pluginPath);
            return handle;
        }
        catch
        {
            loadContext.Unload();
            throw;
        }
    }

    private async Task UnloadCoreAsync(string pluginName)
    {
        DynamicPluginContext? context;
        lock (_sync)
        {
            if (!_contexts.Remove(pluginName, out context))
                return;

            if (_handles.TryGetValue(pluginName, out var handle))
            {
                handle.IsLoaded = false;
                handle.Services = null;
                _handles.Remove(pluginName);
            }
        }

        try
        {
            await context.DisposeAsync().ConfigureAwait(false);
            _logger?.LogInformation("已动态卸载插件 {PluginName}。", pluginName);
        }
        catch (Exception ex)
        {
            // 卸载尽力而为：回调或容器释放异常不阻止句柄回收
            _logger?.LogError(ex, "动态卸载插件 {PluginName} 时发生异常。", pluginName);
        }
    }

    private static string ResolvePluginPath(PluginEntry entry)
    {
        var directory = string.IsNullOrWhiteSpace(entry.PluginDirectory)
            ? AppDomain.CurrentDomain.BaseDirectory
            : entry.PluginDirectory;

        if (!Path.IsPathRooted(directory))
            directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, directory);

        if (string.IsNullOrWhiteSpace(entry.AssemblyFileName))
            throw new ArgumentException("AssemblyFileName 不能为空。", nameof(entry));

        return Path.GetFullPath(Path.Combine(directory, entry.AssemblyFileName));
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PluginManager));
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
            List<string> names;
            lock (_sync)
            {
                names = _contexts.Keys.ToList();
            }

            foreach (var name in names)
            {
                await UnloadCoreAsync(name).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
