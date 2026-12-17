using DemoContract;
using VgAutoDrill.Infrastructure.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;

namespace DynamicPlugin;

/// <summary>
/// 测试插件入口：实现 IDynamicPluginSetup，
/// 把生命周期各阶段追加写入配置指定的探针文件，供测试断言调用顺序。
/// </summary>
public sealed class DynamicProbePluginSetup : IDynamicPluginSetup
{
    private const string ConfigFileName = "DynamicProbePlugin.json";
    private const string SectionName = "DynamicProbe";

    private string? _probeFile;
    private string? _throwAt;

    public DynamicProbePluginSetup(PluginSetupDescriptor pluginSetupDescriptor)
    {
        PluginDescriptor = pluginSetupDescriptor;
    }

    public PluginSetupDescriptor PluginDescriptor { get; }

    public void Install(IServiceCollection services, IConfigurationBuilder configurationBuilder)
    {
        var pluginDirectory = Path.GetDirectoryName(PluginDescriptor.PluginFilePath) ?? AppContext.BaseDirectory;
        var configPath = Path.Combine(pluginDirectory, ConfigFileName);
        configurationBuilder.AddJsonFile(configPath, optional: true, reloadOnChange: false);

        IConfiguration configuration;
        try
        {
            configuration = configurationBuilder.Build();
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or JsonException)
        {
            var jsonException = FindJsonException(ex);
            var location = jsonException?.LineNumber.HasValue == true
                ? $"（行 {jsonException.LineNumber.Value + 1}，位置 {jsonException.BytePositionInLine}）"
                : string.Empty;
            throw new InvalidOperationException(
                $"探针插件配置文件格式错误：{configPath}{location}。请检查 JSON 语法以及 {SectionName} 节结构。",
                jsonException ?? ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InvalidOperationException($"无权访问探针插件配置文件：{configPath}。{ex.Message}", ex);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException($"无法读取探针插件配置文件：{configPath}。{ex.Message}", ex);
        }

        var probeFile = configuration[$"{SectionName}:ProbeFile"];
        if (!string.IsNullOrWhiteSpace(probeFile) && !Path.IsPathRooted(probeFile))
        {
            // 相对路径按宿主程序目录解析，与默认 plugins-cache 目录（{宿主目录}/plugins-cache）保持一致。
            probeFile = Path.Combine(AppContext.BaseDirectory, probeFile);
        }

        _probeFile = probeFile;
        _throwAt = configuration[$"{SectionName}:ThrowAt"];

        AppendProbe($"{PluginDescriptor.PluginName}{PluginDescriptor.Version} installed at:{DateTime.Now}");
        ThrowIfConfigured("Install");

        services.AddSingleton<IGreetingPlugin, DynamicGreetingPlugin>();
    }

    public void OnLoaded(IServiceProvider pluginServices)
    {
        var greeting = pluginServices.GetService<IGreetingPlugin>();
        AppendProbe($"OnLoaded:{greeting?.Greet("loaded")}");
        ThrowIfConfigured("OnLoaded");
    }

    public void OnUnloading()
    {
        AppendProbe("OnUnloading");
        ThrowIfConfigured("OnUnloading");
    }

    private static JsonException? FindJsonException(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is JsonException jsonException)
                return jsonException;
        }

        return null;
    }

    private void ThrowIfConfigured(string stage)
    {
        if (string.IsNullOrWhiteSpace(_throwAt)) return;
        if (string.Equals(_throwAt, stage, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"探针插件在 {stage} 阶段按配置模拟失败。");
    }

    private void AppendProbe(string line)
    {
        if (string.IsNullOrWhiteSpace(_probeFile)) return;
        try
        {
            // 探针文件所在目录（如 plugins-cache）缺失时自动补齐。
            var directory = Path.GetDirectoryName(_probeFile);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.AppendAllText(_probeFile, line + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidOperationException($"探针插件无法写入探针文件：{_probeFile}。{ex.Message}", ex);
        }
    }
}
