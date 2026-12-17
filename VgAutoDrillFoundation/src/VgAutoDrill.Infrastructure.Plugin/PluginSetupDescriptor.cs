using System.Reflection;

namespace VgAutoDrill.Infrastructure.Plugin;

public class PluginSetupDescriptor
{
    public PluginSetupDescriptor(string pluginFilePath,
        Assembly pluginAssembly,
        Type pluginSetupType,
        PluginEntry pluginOptions)
    {
        PluginFilePath = pluginFilePath;
        PluginAssembly = pluginAssembly;
        PluginSetupType = pluginSetupType;
        PluginOptions = pluginOptions;
    }

    public string PluginFilePath { get; }
    public string PluginName => PluginOptions.SetupItemName;
    public string DisplayName => PluginOptions.DisplayName;
    public string Version => PluginOptions.Version;
    public string Description => PluginOptions.Description;
    public Assembly PluginAssembly { get; }
    public Type PluginSetupType { get; }
    public PluginEntry PluginOptions { get; }

    public IPluginSetupItem? Create()
    {
        var setupInstance = Activator.CreateInstance(PluginSetupType, this) as IPluginSetupItem;
        return setupInstance;
    }
}
