using DemoContract;
using Microsoft.Extensions.Options;

namespace DemoPlugin;

internal class GreetingPlugin : IGreetingPlugin
{
    private readonly GreetingPluginOptions _options;
    private readonly GreetingPluginExtraOptions _extraOptions;

    public GreetingPlugin(IOptions<GreetingPluginOptions> options, IOptions<GreetingPluginExtraOptions> extraOptions)
    {
        _options = options.Value;
        _extraOptions = extraOptions.Value;
    }

    public string Greet(string name)
    {
        var target = string.IsNullOrWhiteSpace(name) ? _options.DefaultName : name;
        var greeting = $"{_options.Message}, {target}! (by {_options.PluginTag})";

        if (!string.IsNullOrWhiteSpace(_extraOptions.Prefix))
            greeting = _extraOptions.Prefix + greeting;
        if (!string.IsNullOrWhiteSpace(_extraOptions.ExtraTag))
            greeting += $" [{_extraOptions.ExtraTag}]";
        if (!string.IsNullOrWhiteSpace(_extraOptions.Suffix))
            greeting += _extraOptions.Suffix;

        return greeting;
    }
}
