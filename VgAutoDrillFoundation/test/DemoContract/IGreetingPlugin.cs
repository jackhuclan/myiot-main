namespace DemoContract;

/// <summary>
/// 插件向宿主暴露的服务契约。
/// </summary>
public interface IGreetingPlugin
{
    string Greet(string name);
}
