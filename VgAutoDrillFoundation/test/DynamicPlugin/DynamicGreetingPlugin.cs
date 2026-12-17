using DemoContract;

namespace DynamicPlugin;

internal sealed class DynamicGreetingPlugin : IGreetingPlugin
{
    public string Greet(string name) => $"DynamicProbe:{name}";
}
