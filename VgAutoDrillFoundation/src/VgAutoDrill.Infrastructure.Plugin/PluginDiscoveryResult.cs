namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 插件包发现结果：插件包条目列表与扫描过程中的跳过/错误信息。
/// </summary>
public sealed class PluginDiscoveryResult
{
    public List<PluginPackageEntry> Plugins { get; } = new();

    /// <summary>扫描过程中被跳过或失败的信息（不阻断其它插件发现）。</summary>
    public List<string> Errors { get; } = new();
}
