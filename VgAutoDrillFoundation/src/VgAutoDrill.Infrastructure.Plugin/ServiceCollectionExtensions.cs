using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace VgAutoDrill.Infrastructure.Plugin;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// web api的注册插件
    /// </summary>
    /// <param name="services">宿主服务集合。</param>
    /// <param name="configuration"></param>
    public static void AddPlugin(this IServiceCollection services, IConfigurationManager configuration)
    {
        var options = configuration.GetSection(nameof(PluginSetupOptions)).Get<PluginSetupOptions>();
        if (options is null) return;

        foreach (var plugin in PluginSetupSelector.LoadFrom(options))
        {
            plugin.Install(services, configuration);
        }
    }

    /// <summary>
    /// 在宿主 BuildServiceProvider() 执行前按 PluginPackageOptions 配置加载 NuGet 包插件，
    /// 并将插件服务与合并配置注入宿主 IServiceCollection。
    /// 行为与 PluginPackageManager.LoadConfiguredPackagesAsync 兼容：缓存优先、单包失败隔离、
    /// 已预加载的 PackageId 在后续调用及运行期批量加载中跳过。
    /// </summary>
    /// <param name="services">宿主服务集合。</param>
    /// <param name="configuration">宿主配置；为空时从服务集合中已注册的 IConfiguration 解析。</param>
    /// <param name="logger">可选日志记录器，用于记录单个包加载失败。</param>
    public static IServiceCollection AddPackages(
        this IServiceCollection services,
        IConfiguration? configuration = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddPluginRuntimeCore(configuration);

        var resolvedConfiguration = configuration
                                    ?? ResolveRegisteredConfiguration(services)
                                    ?? new ConfigurationBuilder().Build();
        var entries = PluginPackageLoader.ReadEnabledEntries(resolvedConfiguration);
        if (entries.Count == 0) return services;

        var preloadedPackages = GetOrAddPreloadedPackages(services);
        var loader = new PluginPackageLoader(logger);
        var currentConfiguration = resolvedConfiguration;

        foreach (var entry in entries)
        {
            if (preloadedPackages.Contains(entry.PackageId)) continue;

            try
            {
                var loaded = LoadConfiguredAssemblyAsync(loader, entry).GetAwaiter().GetResult();
                try
                {
                    // 先写入暂存集合，Install 失败时不污染宿主服务集合；成功后整体并入宿主集合
                    var staging = new ServiceCollection();
                    var pluginConfiguration = PluginSetupInstallation.RegisterPlugin(
                        loaded.Setup,
                        loaded.DescriptorOptions,
                        staging,
                        currentConfiguration);

                    services.RemoveAll<IConfiguration>();
                    foreach (var descriptor in staging)
                        services.Add(descriptor);

                    entry.PackagePath = loaded.PluginPath;
                    entry.PackageDescription = loaded.PackageDescription;
                    currentConfiguration = pluginConfiguration;
                    preloadedPackages.PackageIds.Add(entry.PackageId);
                }
                catch
                {
                    loaded.Unload();
                    throw;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 单个包插件加载失败不影响其它插件和宿主启动
                logger?.LogError(ex, "加载 NuGet 包插件 {PluginName} 失败。", entry.SetupItemName);
            }
        }

        return services;
    }

    /// <summary>
    /// 注册插件运行时（NuGet 包插件的发现/安装/加载/卸载）。未调用本方法时宿主行为与静态加载模式完全一致。
    /// </summary>
    /// <param name="services">宿主服务集合。</param>
    /// <param name="configuration">宿主配置；为空时使用容器中的 IConfiguration。</param>
    public static IServiceCollection AddPluginRuntime(this IServiceCollection services, IConfiguration? configuration = null)
    {
        services.AddPluginRuntimeCore(configuration);
        services.AddHostedService<PluginPackageManagerHostedService>();
        return services;
    }

    private static IServiceCollection AddPluginRuntimeCore(this IServiceCollection services, IConfiguration? configuration = null)
    {
        services.TryAddSingleton<PluginPackageManager>(sp =>
        {
            var config = configuration
                         ?? sp.GetService<IConfiguration>()
                         ?? new ConfigurationBuilder().Build();
            return new PluginPackageManager(
                config,
                sp.GetService<ILogger<PluginPackageManager>>(),
                sp.GetService<PreloadedPluginPackages>());
        });
        services.TryAddSingleton<IPluginPackageManager>(sp => sp.GetRequiredService<PluginPackageManager>());

        return services;
    }

    private static async Task<PluginAssemblyHandle> LoadConfiguredAssemblyAsync(
        PluginPackageLoader loader,
        PluginPackageEntry entry)
    {
        return await loader.TryLoadCachedPackageAsync(entry).ConfigureAwait(false)
               ?? await loader.LoadPackageAsync(entry).ConfigureAwait(false);
    }

    private static IConfiguration? ResolveRegisteredConfiguration(IServiceCollection services)
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var descriptor = services[i];
            if (descriptor.ServiceType == typeof(IConfiguration)
                && descriptor.ImplementationInstance is IConfiguration configuration)
            {
                return configuration;
            }
        }

        return null;
    }

    private static PreloadedPluginPackages GetOrAddPreloadedPackages(IServiceCollection services)
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var descriptor = services[i];
            if (descriptor.ServiceType == typeof(PreloadedPluginPackages)
                && descriptor.ImplementationInstance is PreloadedPluginPackages existing)
            {
                return existing;
            }
        }

        var marker = new PreloadedPluginPackages();
        services.AddSingleton(marker);
        return marker;
    }
}
