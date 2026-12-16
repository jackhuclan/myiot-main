using System.Reflection;
using Microsoft.Extensions.Configuration;

namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 插件发现的集中入口：统一完成“从宿主配置读取 PluginSetupOptions → 加载程序集 → 创建 PluginSetupItem”。
/// 所有中间状态都是单次调用的局部变量，避免共享静态集合导致跨调用/并发污染。
/// </summary>
internal static class PluginSetupSelector
{
    public static List<IPluginSetupItem> LoadFrom(IConfiguration configuration)
    {
        var options = configuration.GetSection(nameof(PluginSetupOptions)).Get<PluginSetupOptions>();
        return options is null ? new List<IPluginSetupItem>() : LoadFrom(options);
    }

    public static List<IPluginSetupItem> LoadFrom(PluginSetupOptions pluginOptions)
    {
        var pluginSetupItems = new List<IPluginSetupItem>();
        if (pluginOptions is null || pluginOptions.Count == 0)
        {
            return pluginSetupItems;
        }

        foreach (var setupItemDescriptor in PopulatePluginSetupItems(pluginOptions))
        {
            var pluginSetupItem = setupItemDescriptor.Create();
            if (pluginSetupItem != null)
            {
                pluginSetupItems.Add(pluginSetupItem);
            }
        }

        return pluginSetupItems;
    }

    private static HashSet<PluginSetupDescriptor> PopulatePluginSetupItems(PluginSetupOptions pluginOptions)
    {
        var pluginSetupDescriptors = new HashSet<PluginSetupDescriptor>();

        var disabledPluginNames = pluginOptions.Where(x => !x.Enabled)
            .Select(x => x.PluginName)
            .Distinct()
            .ToList();

        foreach (var assemblyEntry in pluginOptions.Where(x => x.Enabled && x.LoadMode == PluginLoadMode.Static))
        {
            var absolutePath = assemblyEntry.PluginDirectory;
            if (!Path.IsPathRooted(absolutePath))
                absolutePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, absolutePath);

            var pluginPath = Path.Combine(absolutePath, assemblyEntry.AssemblyFileName);

            if (!File.Exists(pluginPath)) continue;
            var assembly = Assembly.LoadFrom(Path.GetFullPath(pluginPath));

            Predicate<Type> isPluginSetupItem = t => t.IsAssignableTo(typeof(IPluginSetupItem)) && !t.IsAbstract;

            var pluginSetupItemTypeList = assembly.GetTypes()
                .Where(t => isPluginSetupItem(t) && assemblyEntry.PluginName == t.Name && !disabledPluginNames.Contains(t.Name))
                .ToList();

            foreach (var pluginSetupItemType in pluginSetupItemTypeList)
            {
                pluginSetupDescriptors.Add(new PluginSetupDescriptor(
                    pluginPath,
                    assemblyEntry.PluginName,
                    assembly,
                    pluginSetupItemType,
                    assemblyEntry
                    ));
            }
        }

        return pluginSetupDescriptors;
    }
}
