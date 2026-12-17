using VgAutoDrill.Infrastructure.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace UnitTest.VgAutoDrill.Infrastructure;

public class PluginSetupSelectorTest
{
    [Fact]
    public void CanInstallPlugin()
    {
        var pluginSetupOptions = ConfigurePluginSetupOpticonfons("PluginAppSettings.json");
        var pluginSetupItems = PluginSetupSelector.LoadFrom(pluginSetupOptions);
        Assert.Equal(2, pluginSetupItems.Count);
        Assert.Contains(pluginSetupItems, p => p.PluginDescriptor.PluginName == "FakePluginSetup");
        Assert.Contains(pluginSetupItems, p => p.PluginDescriptor.PluginName == "FakePluginSetup2");
    }

    [Fact]
    public void LoadMode_DefaultsToStatic_WhenAbsentInConfiguration()
    {
        var pluginSetupOptions = ConfigurePluginSetupOpticonfons("PluginAppSettings.json");
        Assert.All(pluginSetupOptions, entry => Assert.Equal(PluginLoadMode.Static, entry.LoadMode));
    }

    [Fact]
    public void StaticLoading_SkipsDynamicModeEntries()
    {
        var pluginSetupOptions = new PluginSetupOptions
        {
            new PluginEntry
            {
                Enabled = true,
                PluginDirectory = ".",
                AssemblyFileName = "UnitTest.VgAutoDrill.Infrastructure.dll",
                SetupItemName = "FakePluginSetup",
                LoadMode = PluginLoadMode.Static
            },
            new PluginEntry
            {
                Enabled = true,
                PluginDirectory = ".",
                AssemblyFileName = "UnitTest.VgAutoDrill.Infrastructure.dll",
                SetupItemName = "FakePluginSetup2",
                LoadMode = PluginLoadMode.Dynamic
            }
        };

        var pluginSetupItems = PluginSetupSelector.LoadFrom(pluginSetupOptions);
        var item = Assert.Single(pluginSetupItems);
        Assert.Equal("FakePluginSetup", item.PluginDescriptor.PluginName);
    }

    [Fact]
    public void LoadFrom_DoesNotLeakDescriptorsAcrossCalls()
    {
        var pluginSetupOptions = ConfigurePluginSetupOpticonfons("PluginAppSettings.json");
        Assert.Equal(2, PluginSetupSelector.LoadFrom(pluginSetupOptions).Count);

        // 空配置再次发现不得复用上一次调用的静态描述符
        Assert.Empty(PluginSetupSelector.LoadFrom(new PluginSetupOptions()));
    }

    private static PluginSetupOptions ConfigurePluginSetupOpticonfons(string jsonFile)
    {
        var configurationBuilder = new ConfigurationBuilder();
        configurationBuilder.AddJsonFile(jsonFile);
        var configuration = configurationBuilder.Build();
        var pluginSetupOptions = new PluginSetupOptions();
        configuration.GetSection(nameof(PluginSetupOptions)).Bind(pluginSetupOptions);
        return pluginSetupOptions;
    }
}
