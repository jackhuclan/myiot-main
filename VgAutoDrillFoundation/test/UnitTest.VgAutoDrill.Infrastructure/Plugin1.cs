using Microsoft.Extensions.Options;

namespace UnitTest.VgAutoDrill.Infrastructure;

internal class Plugin1 : IPlugin1
{
    private readonly FakePluginSetupOptions _fakePluginSetupOptions;

    public Plugin1(IOptions<FakePluginSetupOptions> options)
    {
        _fakePluginSetupOptions = options.Value;
    }

    public string DoSomething()
    {
        return "PluginTest";
    }
}
