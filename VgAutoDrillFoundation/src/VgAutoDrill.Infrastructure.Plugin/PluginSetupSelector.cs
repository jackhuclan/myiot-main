using System.Reflection;

namespace VgAutoDrill.Infrastructure.Plugin;

internal class PluginSetupSelector
{
    public static List<IPluginSetupItem> LoadFrom(PluginSetupOptions pluginOptions)
    {
        ArgumentNullException.ThrowIfNull(pluginOptions);
        var pluginSetupItems = new List<IPluginSetupItem>();
        if (pluginOptions.Count == 0) return pluginSetupItems;

        var disabledPluginNames = pluginOptions.Where(x => !x.Enabled)
            .Select(x => x.SetupItemName)
            .Distinct(StringComparer.Ordinal)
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
                .Where(t => isPluginSetupItem(t) && assemblyEntry.SetupItemName == t.Name && !disabledPluginNames.Contains(t.Name))
                .ToList();

            foreach (var pluginSetupItemType in pluginSetupItemTypeList)
            {
                var descriptor = new PluginSetupDescriptor(
                    pluginPath,
                    assembly,
                    pluginSetupItemType,
                    assemblyEntry);
                var setupItem = descriptor.Create();
                if (setupItem != null)
                {
                    pluginSetupItems.Add(setupItem);
                }
            }
        }

        return pluginSetupItems;
    }
}
