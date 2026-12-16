namespace DemoPlugin;

/// <summary>
/// 由 conf/Extra.json 提供的附加展示配置。
/// 所有字段均带安全默认值：文件缺失、字段缺失或解析失败时，
/// 保持原有 GreetingPluginOptions 的行为不变。
/// </summary>
public class GreetingPluginExtraOptions
{
    /// <summary>附加在问候语之前的前缀。</summary>
    public string Prefix { get; set; } = string.Empty;

    /// <summary>附加在问候语之后的方括号标记。</summary>
    public string ExtraTag { get; set; } = string.Empty;

    /// <summary>附加在问候语末尾的后缀。</summary>
    public string Suffix { get; set; } = string.Empty;
}
