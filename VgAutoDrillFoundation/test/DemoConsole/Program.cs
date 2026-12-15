using DemoContract;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VgAutoDrill.Infrastructure.Plugin;

// 1. 加载宿主配置（ConfigurationManager 同时实现 IConfigurationBuilder / IConfigurationManager，
//    可直接传给目标框架提供的 AddPlugin 扩展）
var configuration = new ConfigurationManager();
configuration.SetBasePath(AppContext.BaseDirectory);
configuration.AddJsonFile("appsettings.json", optional: false);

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
    Console.WriteLine($"  - {entry.PluginName}: Enabled={entry.Enabled}, " +
                      $"Assembly={entry.AssemblyFileName}, Directory={entry.PluginDirectory}");
}

// 3. 按配置加载插件并注入服务（目标框架统一使用 AddPlugin）
var services = new ServiceCollection();
services.AddPlugin(configuration);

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
