using Microsoft.Extensions.Options;

namespace UnitTest.VgAutoDrill.Infrastructure;

internal class Plugin2 : IPlugin2
{
    private readonly FakePluginSetup2Options _fakePluginSetup2Options;

    public Plugin2(IOptions<FakePluginSetup2Options> options)
    {
        _fakePluginSetup2Options = options.Value;
    }

    public string SayHello() { return "PluginTest2"; }
}
