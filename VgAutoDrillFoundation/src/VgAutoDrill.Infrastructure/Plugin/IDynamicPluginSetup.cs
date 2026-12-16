namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 动态插件的可选生命周期契约。
/// 旧插件只需实现 IPluginSetupItem，无需实现本接口即可按 Dynamic 模式加载。
/// </summary>
public interface IDynamicPluginSetup : IPluginSetupItem
{
    /// <summary>
    /// 插件独立容器构建完成后回调，插件可在此完成启动期逻辑。
    /// </summary>
    void OnLoaded(IServiceProvider pluginServices);

    /// <summary>
    /// 插件卸载前回调，插件应在此释放外部资源、退订事件。
    /// </summary>
    void OnUnloading();
}
