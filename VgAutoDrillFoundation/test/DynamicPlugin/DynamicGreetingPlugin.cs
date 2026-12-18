using DemoContract;

namespace DynamicPlugin;

internal sealed class DynamicGreetingPlugin : IGreetingPlugin
{
    private const string GreetingPrefix = "DynamicProbe";

    public string Greet(string name) => FormatGreeting(name, TryGetAssemblyVersion());

    /// <summary>
    /// 组合问候文本；版本号不可用时退化为原有问候格式，不影响问候逻辑。
    /// </summary>
    internal static string FormatGreeting(string name, string? version)
    {
        var greeting = $"{GreetingPrefix}:{name}";
        return string.IsNullOrWhiteSpace(version) ? greeting : $"{greeting} (v{version.Trim()})";
    }

    /// <summary>
    /// 读取当前程序集的版本号；程序集信息不可用时返回 null，由调用方安全降级。
    /// </summary>
    internal static string? TryGetAssemblyVersion()
    {
        try
        {
            return typeof(DynamicGreetingPlugin).Assembly.GetName().Version?.ToString();
        }
        catch
        {
            // 反射/加载上下文异常时不阻断问候流程
            return null;
        }
    }
}
