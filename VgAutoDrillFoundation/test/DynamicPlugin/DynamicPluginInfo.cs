using DemoContract;

namespace DynamicPlugin;

internal sealed class DynamicPluginInfo : IPluginInfo
{
    public string DisplayName => "DynamicPlugin 示例插件";

    public string Version => typeof(DynamicPluginInfo).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public string Description =>
        "实现 IPluginSetupItem + IDynamicPluginSetup，演示运行期动态加载、独立依赖注入容器、生命周期回调与卸载。";
}
