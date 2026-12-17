using DemoContract;

namespace DynamicPluginWin;

/// <summary>
/// 宿主默认问候插件：由主窗体直接注入使用，不依赖动态插件包加载。
/// </summary>
internal sealed class DefaultGreetingPlugin : IGreetingPlugin
{
    public string Greet(string name) => $"DefaultGreeting:{name}";
}
