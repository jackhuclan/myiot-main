using VgAutoDrill.Infrastructure.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace UnitTest.VgAutoDrill.Infrastructure;

public class HostBuilderExtensionsTest
{
    [Fact]
    public void TestAddBothPluginsWithExpectedServices()
    {
        using var host = Host.CreateDefaultBuilder()
            .ConfigureHostConfiguration(configurationBuilder => configurationBuilder.AddJsonFile("PluginAppSettings.json"))
            .UsePlugins()
            .Build();

        // both plugins should be discovered and registered
        var plugin1 = host.Services.GetRequiredService<IPlugin1>();
        var plugin2 = host.Services.GetRequiredService<IPlugin2>();
        Assert.NotNull(plugin1);
        Assert.NotNull(plugin2);

        // plugin public entry points should be callable with expected results
        Assert.Equal("PluginTest", plugin1.DoSomething());
        Assert.Equal("PluginTest2", plugin2.SayHello());

        // plugins are registered as singletons
        Assert.Same(plugin1, host.Services.GetRequiredService<IPlugin1>());
        Assert.Same(plugin2, host.Services.GetRequiredService<IPlugin2>());

        // each plugin's own configuration should be bound to its options
        var pluginOptions = host.Services.GetRequiredService<IOptions<FakePluginSetupOptions>>().Value;
        Assert.Equal("this is property for plugin 1", pluginOptions.MyProperty);
        Assert.Equal(TestKind.Two, pluginOptions.TestKind);

        var pluginOptions2 = host.Services.GetRequiredService<IOptions<FakePluginSetup2Options>>().Value;
        Assert.Equal("this is property for plugin 2", pluginOptions2.MyProperty);

        // plugin configuration should be merged into the host configuration (later plugin wins)
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        Assert.NotNull(configuration);
        var section = configuration.GetSection("OverridableSettings:VgAutoDrill");
        Assert.False(section.GetValue<bool>("EnableLogging"));
        Assert.Equal("Information", section.GetValue<string>("LogLevel"));
        Assert.Equal(3, section.GetValue<int>("MaxRetries"));
    }

    [Fact]
    public void TestAddBothPluginsViaServiceCollection()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("PluginAppSettings.json")
            .Build();

        services.UsePlugins(configuration);

        using var provider = services.BuildServiceProvider();

        var plugin1 = provider.GetRequiredService<IPlugin1>();
        var plugin2 = provider.GetRequiredService<IPlugin2>();
        Assert.Equal("PluginTest", plugin1.DoSomething());
        Assert.Equal("PluginTest2", plugin2.SayHello());

        var pluginOptions = provider.GetRequiredService<IOptions<FakePluginSetupOptions>>().Value;
        Assert.Equal("this is property for plugin 1", pluginOptions.MyProperty);
        Assert.Equal(TestKind.Two, pluginOptions.TestKind);

        var pluginOptions2 = provider.GetRequiredService<IOptions<FakePluginSetup2Options>>().Value;
        Assert.Equal("this is property for plugin 2", pluginOptions2.MyProperty);
    }

    [Fact]
    public void TestAddOnePlugin()
    {
        var host = Host.CreateDefaultBuilder()
            .ConfigureHostConfiguration(configurationBuilder => configurationBuilder.AddJsonFile("PluginAppSettings2.json"))
            .UsePlugins()
            .Build();
        _ = host.RunAsync();

        var plugin1 = host.Services.GetService<IPlugin1>();
        var plugin2 = host.Services.GetService<IPlugin2>();
        var pluginOptions = host.Services.GetService<IOptions<FakePluginSetupOptions>>()?.Value;
        Assert.NotNull(plugin1);
        Assert.NotNull(plugin1.DoSomething());
        Assert.NotNull(pluginOptions?.MyProperty);

        Assert.Null(plugin2); // plugin2 should not be registered in this test)

        var configuration = host.Services.GetService<IConfiguration>();
        Assert.NotNull(configuration);
        var section = configuration.GetSection("OverridableSettings:VgAutoDrill");
        Assert.True(section.GetValue<bool>("EnableLogging"));
        Assert.Equal("Error", section.GetValue<string>("LogLevel"));
        Assert.Equal(2, section.GetValue<int>("MaxRetries"));
    }

    [Fact]
    public void TestAddPlugin2()
    {
        var host = Host.CreateDefaultBuilder()
            .ConfigureHostConfiguration(configurationBuilder => configurationBuilder.AddJsonFile("PluginAppSettings.json"))
            .UsePlugins()
            .Build();
        _ = host.RunAsync();

        var plugin1 = host.Services.GetService<IPlugin1>();
        var plugin2 = host.Services.GetService<IPlugin2>();
        var pluginOptions = host.Services.GetService<IOptions<FakePluginSetupOptions>>()?.Value;
        var pluginOptions2 = host.Services.GetService<IOptions<FakePluginSetup2Options>>()?.Value;
        Assert.NotNull(plugin1);
        Assert.NotNull(plugin2);
        Assert.NotNull(plugin1.DoSomething());
        Assert.NotNull(plugin2.SayHello());
        Assert.NotNull(pluginOptions?.MyProperty);
        Assert.NotNull(pluginOptions2?.MyProperty);

        var configuration = host.Services.GetService<IConfiguration>();
        Assert.NotNull(configuration);
        var section = configuration.GetSection("OverridableSettings:VgAutoDrill");
        Assert.False(section.GetValue<bool>("EnableLogging"));
        Assert.Equal("Information", section.GetValue<string>("LogLevel"));
        Assert.Equal(3, section.GetValue<int>("MaxRetries"));
    }
}
