using Microsoft.Extensions.Hosting;

namespace VgAutoDrill.Infrastructure.Plugin;

public static class HostApplicationBuilderExtensions
{
    public static void AddPlugin(this IHostApplicationBuilder hostApplicationBuilder)
    {
        hostApplicationBuilder.Services.AddPlugin(hostApplicationBuilder.Configuration);
    }
}
