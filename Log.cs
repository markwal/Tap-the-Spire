using MegaCrit.Sts2.Core.Logging;
using TapTheSpire.Config;

namespace TapTheSpire;

internal static class Log
{
    private static readonly Logger _logger = new(Plugin.ModId, LogType.Generic);

    public static void Info(string message) => _logger.Info(message);

    public static void Debug(string message)
    {
        if (TapTheSpireConfig.Current.DebugLogging)
            _logger.Info($"[DEBUG] {message}");
    }

    public static void Warn(string message) => _logger.Warn(message);

    public static void Error(string message) => _logger.Error(message);
}
