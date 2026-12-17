using DemoContract;
using VgAutoDrill.Infrastructure.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DynamicPluginWin;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);

        Application.ThreadException += (_, e) => ShowFatal(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ShowFatal(e.ExceptionObject as Exception);

        // 以宿主程序目录为基准加载 appsettings.json（配置缺失时仍可启动，使用空配置）
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
            .Build();

        // 注册动态插件运行时，PluginPackageOptions 由运行时从配置中绑定；
        // 启动时按配置预加载已启用的包插件，具体加载/卸载仍可在界面中手动操作
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IGreetingPlugin, DefaultGreetingPlugin>();
        services.AddPluginRuntime(configuration);
        using var provider = services.BuildServiceProvider();

        var packageManager = provider.GetRequiredService<IPluginPackageManager>();
        var defaultGreetingPlugin = provider.GetRequiredService<IGreetingPlugin>();
        packageManager.LoadConfiguredPackagesAsync().GetAwaiter().GetResult();
        Application.Run(new MainForm(packageManager, defaultGreetingPlugin));
        // 退出后 provider 释放会再次确保所有动态插件已卸载
    }

    private static void ShowFatal(Exception? exception)
    {
        if (exception is null) return;

        MessageBox.Show(
            $"发生未处理的异常：{exception}",
            "DynamicPluginWin",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }
}
