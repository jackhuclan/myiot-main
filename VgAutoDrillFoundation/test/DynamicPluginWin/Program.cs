using DemoContract;
using VgAutoDrill.Infrastructure.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NLog;
using NLog.Config;
using NLog.Extensions.Logging;
using NLog.Targets;

namespace DynamicPluginWin;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // 最先初始化 NLog，保证启动阶段（含未处理异常）的日志也能落盘
        ConfigureNLog();
        var logger = LogManager.GetLogger("DynamicPluginWin.Program");

        try
        {
            logger.Info("应用启动，日志目录：{0}", Path.Combine(AppContext.BaseDirectory, "logs"));

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetHighDpiMode(HighDpiMode.SystemAware);

            Application.ThreadException += (_, e) => ShowFatal(logger, e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => ShowFatal(logger, e.ExceptionObject as Exception);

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
            services.AddTransient<MainForm>();
            // 接入 NLog 作为 Microsoft.Extensions.Logging 的提供程序
            services.AddLogging(builder =>
            {
                builder.ClearProviders();
                builder.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Information);
                builder.AddNLog();
            });
            //services.AddPackages(configuration);
            services.AddPluginRuntime(configuration);
            using var provider = services.BuildServiceProvider();

            var mainForm = provider.GetRequiredService<MainForm>();
            var packageManager = provider.GetRequiredService<IPluginPackageManager>();
            packageManager.LoadConfiguredPackagesAsync().GetAwaiter().GetResult();
            Application.Run(mainForm);

            logger.Info("应用正常退出");
        }
        catch (Exception ex)
        {
            logger.Fatal(ex, "应用启动或运行期间发生未处理异常");
            throw;
        }
        finally
        {
            // 刷新并关闭 NLog，避免退出时丢失日志
            LogManager.Shutdown();
        }
    }

    /// <summary>
    /// 加载运行目录下的 NLog.config；配置缺失或加载失败时退回内置文件目标配置，
    /// 确保日志目录（logs）始终可用。
    /// </summary>
    private static void ConfigureNLog()
    {
        var configPath = Path.Combine(AppContext.BaseDirectory, "NLog.config");
        try
        {
            if (File.Exists(configPath))
            {
                LogManager.Setup().LoadConfigurationFromFile(configPath, optional: false);
                return;
            }
        }
        catch
        {
            // 配置文件损坏时继续走内置兜底配置
        }

        var fallback = new NLog.Config.LoggingConfiguration();
        var fileTarget = new FileTarget("file")
        {
            FileName = "${basedir}/logs/app-${shortdate}.log",
            ArchiveFileName = "${basedir}/logs/archive/app-${shortdate}.{#}.log",
            ArchiveAboveSize = 10 * 1024 * 1024,
            ArchiveNumbering = ArchiveNumberingMode.Sequence,
            MaxArchiveFiles = 60,
            MaxArchiveDays = 30,
            Encoding = System.Text.Encoding.UTF8,
            KeepFileOpen = false,
            CreateDirs = true,
            Layout = "${longdate} | ${level:uppercase=true:padding=-5} | ${logger} | ${callsite:className=true:methodName=true:includeSourcePath=false} | ${message}${onexception:${newline}${exception:format=tostring}}"
        };
        fallback.AddTarget(fileTarget);
        fallback.AddRule(NLog.LogLevel.Info, NLog.LogLevel.Fatal, fileTarget);
        LogManager.Configuration = fallback;
    }

    private static void ShowFatal(NLog.ILogger logger, Exception? exception)
    {
        if (exception is null) return;

        logger.Fatal(exception, "发生未处理的异常");

        MessageBox.Show(
            $"发生未处理的异常：{exception}",
            "DynamicPluginWin",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }
}
