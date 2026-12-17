using Microsoft.Extensions.Logging;
using NuGet.Common;
using MELogger = Microsoft.Extensions.Logging.ILogger;
using NuGetLogLevel = NuGet.Common.LogLevel;

namespace VgAutoDrill.Infrastructure.Plugin;

/// <summary>
/// 把宿主 Microsoft.Extensions.Logging 适配为 NuGet 客户端日志接口。
/// </summary>
internal sealed class NuGetLoggerAdapter : LoggerBase
{
    private readonly MELogger _logger;

    public NuGetLoggerAdapter(MELogger? logger)
    {
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    }

    public override void Log(ILogMessage message)
    {
        if (message is null) return;
        Write(message.Level, message.Message);
    }

    public override Task LogAsync(ILogMessage message)
    {
        Log(message);
        return Task.CompletedTask;
    }

    private void Write(NuGetLogLevel level, string message)
    {
        switch (level)
        {
            case NuGetLogLevel.Error:
                _logger.LogError("{Message}", message);
                break;
            case NuGetLogLevel.Warning:
                _logger.LogWarning("{Message}", message);
                break;
            case NuGetLogLevel.Information:
            case NuGetLogLevel.Minimal:
                _logger.LogInformation("{Message}", message);
                break;
            default:
                _logger.LogDebug("{Message}", message);
                break;
        }
    }
}
