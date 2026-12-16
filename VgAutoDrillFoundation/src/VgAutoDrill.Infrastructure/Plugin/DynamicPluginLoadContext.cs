using System.Reflection;
using System.Runtime.Loader;

namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 可回收的插件程序集加载上下文。
/// 宿主已有的程序集回落到默认上下文以保证契约类型身份一致，
/// 插件私有依赖优先按 deps.json 解析，其次在插件目录与依赖探测目录内探测。
/// </summary>
internal sealed class DynamicPluginLoadContext : AssemblyLoadContext
{
    private readonly string _pluginDirectory;
    private readonly AssemblyDependencyResolver? _resolver;
    private readonly IReadOnlyList<string> _probeDirectories;

    public DynamicPluginLoadContext(string pluginFilePath, IEnumerable<string>? probeDirectories = null)
        : base($"Plugin:{Path.GetFileNameWithoutExtension(pluginFilePath)}", isCollectible: true)
    {
        var fullPath = Path.GetFullPath(pluginFilePath);
        _pluginDirectory = Path.GetDirectoryName(fullPath) ?? AppContext.BaseDirectory;

        var probes = new List<string>();
        if (probeDirectories is not null)
        {
            foreach (var directory in probeDirectories)
            {
                if (string.IsNullOrWhiteSpace(directory)) continue;
                var full = Path.GetFullPath(directory);
                if (Directory.Exists(full) && !probes.Contains(full, StringComparer.OrdinalIgnoreCase))
                    probes.Add(full);
            }
        }

        // 插件入口程序集所在目录始终参与探测
        if (!probes.Contains(_pluginDirectory, StringComparer.OrdinalIgnoreCase))
            probes.Insert(0, _pluginDirectory);
        _probeDirectories = probes;

        try
        {
            _resolver = new AssemblyDependencyResolver(fullPath);
        }
        catch
        {
            // 缺少或损坏 deps.json 时退化为插件目录探测
            _resolver = null;
        }
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // 1. 宿主已加载或可解析的共享程序集交给默认上下文，避免契约类型身份分裂
        var shared = TryResolveFromDefault(assemblyName);
        if (shared is not null) return shared;

        // 2. 插件私有依赖
        var privatePath = TryResolvePrivate(assemblyName);
        return privatePath is null ? null : LoadFromAssemblyPath(privatePath);
    }

    private static Assembly? TryResolveFromDefault(AssemblyName assemblyName)
    {
        foreach (var assembly in Default.Assemblies)
        {
            if (string.Equals(assembly.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                return assembly;
        }

        try
        {
            return Default.LoadFromAssemblyName(assemblyName);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (FileLoadException)
        {
            return null;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    private string? TryResolvePrivate(AssemblyName assemblyName)
    {
        if (_resolver is not null)
        {
            try
            {
                var resolved = _resolver.ResolveAssemblyToPath(assemblyName);
                if (!string.IsNullOrEmpty(resolved) && File.Exists(resolved))
                    return resolved;
            }
            catch
            {
                // 忽略损坏的 deps.json，继续按目录探测
            }
        }

        if (string.IsNullOrEmpty(assemblyName.Name)) return null;

        // 按探测目录顺序查找：入口程序集目录 → 依赖包最近 lib/{tfm} 目录
        foreach (var directory in _probeDirectories)
        {
            var candidate = Path.Combine(directory, assemblyName.Name + ".dll");
            if (File.Exists(candidate))
                return candidate;

            if (!string.IsNullOrEmpty(assemblyName.CultureName))
            {
                var satellite = Path.Combine(directory, assemblyName.CultureName!, assemblyName.Name + ".resources.dll");
                if (File.Exists(satellite))
                    return satellite;
            }
        }

        return null;
    }
}
