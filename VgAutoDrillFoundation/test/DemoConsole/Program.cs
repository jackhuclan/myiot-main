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
    Console.WriteLine($"  - {entry.PluginName}: Enabled={entry.Enabled}, LoadMode={entry.LoadMode}, " +
                      $"Assembly={entry.AssemblyFileName}, Directory={entry.PluginDirectory}");
}

// 3. 按配置加载静态插件并注入服务（原有行为保持不变）；
//    再注册动态插件运行时（未调用时宿主行为与静态模式完全一致）
var services = new ServiceCollection();
services.AddPlugin(configuration);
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

// 5. 演示动态加载模式：运行期加载 → 调用 → 重载 → 卸载
var dynamicEntry = new PluginEntry
{
    PluginName = "DemoPluginSetup",
    PluginDirectory = "plugins/DemoPlugin",
    AssemblyFileName = "DemoPlugin.dll",
    LoadMode = PluginLoadMode.Dynamic,
    Enabled = true
};

var pluginManager = provider.GetRequiredService<IPluginManager>();

var dynamicHandle = pluginManager.Load(dynamicEntry);
Console.WriteLine("动态加载成功，调用结果：");
Console.WriteLine($"  {dynamicHandle.GetService<IGreetingPlugin>()?.Greet("动态调用")}");

var reloadedHandle = await pluginManager.ReloadAsync(dynamicEntry.PluginName);
Console.WriteLine($"动态重载成功，旧句柄失效：{!dynamicHandle.IsLoaded}");
Console.WriteLine($"  重载后调用结果：{reloadedHandle.GetService<IGreetingPlugin>()?.Greet("重载调用")}");

await pluginManager.UnloadAsync(dynamicEntry.PluginName);
Console.WriteLine($"动态卸载完成，句柄失效：{!reloadedHandle.IsLoaded}");
