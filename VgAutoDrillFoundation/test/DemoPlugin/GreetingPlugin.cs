using DemoContract;
using Microsoft.Extensions.Options;

namespace DemoPlugin;

internal class GreetingPlugin : IGreetingPlugin
{
    private readonly GreetingPluginOptions _options;

    public GreetingPlugin(IOptions<GreetingPluginOptions> options)
    {
        _options = options.Value;
    }

    public string Greet(string name)
    {
        var target = string.IsNullOrWhiteSpace(name) ? _options.DefaultName : name;
        return $"{_options.Message}, {target}! (by {_options.PluginTag})";
    }
}
