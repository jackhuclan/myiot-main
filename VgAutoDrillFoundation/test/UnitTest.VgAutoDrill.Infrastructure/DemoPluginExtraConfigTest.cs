using DemoContract;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VgAutoDrill.Infrastructure.Plugin;

namespace UnitTest.VgAutoDrill.Infrastructure;

/// <summary>
/// 验证 DemoPlugin 的 conf/Extra.json 能被加载、解析并应用到实际行为，
/// 同时确认缺失配置、字段缺失、格式错误时不影响原有行为。
/// </summary>
public class DemoPluginExtraConfigTest
{
    private const string MainConfigJson = """
        {
          "GreetingPluginOptions": {
            "Message": "你好，这是通过配置文件注入的插件",
            "DefaultName": "访客",
            "PluginTag": "DemoPlugin"
          }
        }
        """;

    private const string BaselineForTester =
        "你好，这是通过配置文件注入的插件, Tester! (by DemoPlugin)";

    [Fact]
    public void ValidExtraConfig_IsLoadedAndApplied()
    {
        var result = RunWithExtraConfig("""
            {
              "GreetingPluginExtraOptions": {
                "Prefix": "[P] ",
                "ExtraTag": "T",
                "Suffix": " [S]"
              }
            }
            """);

        Assert.Equal("[P] " + BaselineForTester + " [T] [S]", result);
    }

    [Fact]
    public void MissingFields_UseDefaultsAndKeepPresentField()
    {
        var result = RunWithExtraConfig("""
            {
              "GreetingPluginExtraOptions": {
                "ExtraTag": "OnlyTag"
              }
            }
            """);

        Assert.Equal(BaselineForTester + " [OnlyTag]", result);
    }

    [Fact]
    public void MalformedJson_FallsBackToOriginalBehavior()
    {
        var result = RunWithExtraConfig("""
            {
              "GreetingPluginExtraOptions": {
                "Prefix": "[broken",
            """);

        Assert.Equal(BaselineForTester, result);
    }

    [Fact]
    public void MissingExtraFile_DoesNotAffectOriginalBehavior()
    {
        var result = RunWithExtraConfig(extraJson: null);

        Assert.Equal(BaselineForTester, result);
    }

    [Fact]
    public void EmptyExtraObject_KeepsOriginalBehavior()
    {
        var result = RunWithExtraConfig("{}");

        Assert.Equal(BaselineForTester, result);
    }

    private static string RunWithExtraConfig(string? extraJson)
    {
        var pluginDir = Path.Combine(Path.GetTempPath(), "DemoPluginExtra_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(pluginDir, "conf"));

        try
        {
            File.Copy(
                Path.Combine(AppContext.BaseDirectory, "plugins", "DemoPlugin", "DemoPlugin.dll"),
                Path.Combine(pluginDir, "DemoPlugin.dll"));
            File.WriteAllText(Path.Combine(pluginDir, "DemoPlugin.json"), MainConfigJson);
            if (extraJson is not null)
                File.WriteAllText(Path.Combine(pluginDir, "conf", "Extra.json"), extraJson);

            var configuration = new ConfigurationManager();
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PluginSetupOptions:0:PluginDirectory"] = pluginDir,
                ["PluginSetupOptions:0:AssemblyFileName"] = "DemoPlugin.dll",
                ["PluginSetupOptions:0:SetupItemName"] = "DemoPluginSetup",
                ["PluginSetupOptions:0:Enabled"] = "true",
            });

            var services = new ServiceCollection();
            services.AddPlugin(configuration);
            using var provider = services.BuildServiceProvider();

            return provider.GetRequiredService<IGreetingPlugin>().Greet("Tester");
        }
        finally
        {
            try
            {
                Directory.Delete(pluginDir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 程序集加载后文件可能短暂锁定或占用，交由系统清理临时目录即可
            }
        }
    }
}
