using DemoContract;
using VgAutoDrill.Infrastructure.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

// 1. 加载宿主配置
var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: false)
    .Build();

// 2. 解析插件注册信息
var pluginEntries = configuration.GetSection(nameof(PluginSetupOptions)).Get<PluginSetupOptions>();
if (pluginEntries is null || pluginEntries.Count == 0)
{
    Console.WriteLine("未发现插件注册信息（PluginSetupOptions）。");
    return;
}

Console.WriteLine("解析到的插件注册信息：");
foreach (var entry in pluginEntries)
{
    Console.WriteLine($"  - {entry.SetupItemName}: Enabled={entry.Enabled}, " +
                      $"Assembly={entry.AssemblyFileName}, Directory={entry.PluginDirectory}");
}

// 3. 按配置加载插件并注入服务（静态模式保持原有行为）
var services = new ServiceCollection();
services.UsePlugins(configuration);
// 注册 NuGet 包插件运行时（读取 PluginPackageOptions；本演示未配置包插件）
services.AddPluginRuntime(configuration);

using var provider = services.BuildServiceProvider();

// 4. 从容器解析插件服务并调用，验证注入生效
var greetingPlugin = provider.GetService<IGreetingPlugin>();
if (greetingPlugin is null)
{
    Console.WriteLine("插件注入失败：容器中未解析到 IGreetingPlugin。");
    return;
}

Console.WriteLine("插件注入成功，调用结果：");
Console.WriteLine($"  {greetingPlugin.Greet(string.Empty)}");
Console.WriteLine($"  {greetingPlugin.Greet("DemoConsole")}");

// 5. 可热插拔插件统一以 NuGet 包提供：动态发现/加载/卸载示例见 DynamicPluginWin（IPluginPackageManager）
Console.WriteLine("静态插件演示完成；动态（NuGet 包）插件示例见 DynamicPluginWin。");
