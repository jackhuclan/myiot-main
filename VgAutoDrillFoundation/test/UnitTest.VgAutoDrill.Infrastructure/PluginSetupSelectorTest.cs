using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using VgAutoDrill.Infrastructure.Plugin;

namespace UnitTest.VgAutoDrill.Infrastructure;

public class PluginSetupSelectorTest
{
    [Fact]
    public void CanInstallPlugin()
    {
        var serviceProvider = ConfigurePluginSetupOptions("PluginAppSettings.json");

        var plugin = serviceProvider.GetService<IPluginTest>();
        var plugin2 = serviceProvider.GetService<IPluginTest2>();
        var pluginOptions = serviceProvider.GetService<IOptions<FakePluginSetupOptions>>()?.Value;
        var pluginOptions2 = serviceProvider.GetService<IOptions<FakePluginSetup2Options>>()?.Value;
        Assert.NotNull(plugin);
        Assert.NotNull(plugin2);
        Assert.NotNull(plugin.DoSomething());
        Assert.NotNull(plugin2.DoSomething());
        Assert.NotNull(pluginOptions?.MyProperty);
        Assert.NotNull(pluginOptions2?.MyProperty);
    }

    [Fact]
    public void Plugin2IsNotEnabled()
    {
        var serviceProvider = ConfigurePluginSetupOptions("PluginAppSettings2.json");

        var plugin = serviceProvider.GetService<IPluginTest>();
        var plugin2 = serviceProvider.GetService<IPluginTest2>();
        var pluginOptions = serviceProvider.GetService<IOptions<FakePluginSetupOptions>>()?.Value;
        var pluginOptions2 = serviceProvider.GetService<IOptions<FakePluginSetup2Options>>()?.Value;

        Assert.NotNull(plugin);
        Assert.NotNull(plugin.DoSomething());
        Assert.NotNull(pluginOptions?.MyProperty);

        Assert.Null(plugin2);
        Assert.Null(pluginOptions2?.MyProperty);
    }

    [Fact]
    public void LoadMode_DefaultsToStatic_WhenAbsentInConfiguration()
    {
        var pluginSetupOptions = ConfigurePluginSetupOptionsModel("PluginAppSettings.json");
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
                PluginName = "FakePluginSetup",
                LoadMode = PluginLoadMode.Static
            },
            new PluginEntry
            {
                Enabled = true,
                PluginDirectory = ".",
                AssemblyFileName = "UnitTest.VgAutoDrill.Infrastructure.dll",
                PluginName = "FakePluginSetup2",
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
        var pluginSetupOptions = ConfigurePluginSetupOptionsModel("PluginAppSettings.json");
        Assert.Equal(2, PluginSetupSelector.LoadFrom(pluginSetupOptions).Count);

        // 空配置再次发现不得复用上一次调用的静态描述符
        Assert.Empty(PluginSetupSelector.LoadFrom(new PluginSetupOptions()));
    }

    private static ServiceProvider ConfigurePluginSetupOptions(string jsonFile)
    {
        var serviceCollection = new ServiceCollection();

        ConfigurationManager manager = new ConfigurationManager();
        var configurationBuilder = new ConfigurationBuilder();
        configurationBuilder.AddJsonFile(jsonFile);
        var configuration = configurationBuilder.Build();
        manager.AddConfiguration(configuration);

        serviceCollection.AddPlugin(manager);

        var serviceProvider = serviceCollection.BuildServiceProvider();
        return serviceProvider;
    }

    private static PluginSetupOptions ConfigurePluginSetupOptionsModel(string jsonFile)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(jsonFile)
            .Build();
        var pluginSetupOptions = new PluginSetupOptions();
        configuration.GetSection(nameof(PluginSetupOptions)).Bind(pluginSetupOptions);
        return pluginSetupOptions;
    }
}
