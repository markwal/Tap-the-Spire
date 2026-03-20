using MegaCrit.Sts2.Core.Logging;
using TapASpire.Config;

namespace TapASpire;

internal static class Log
{
    private static readonly Logger _logger = new(Plugin.ModId, LogType.Generic);

    public static void Info(string message) => _logger.Info(message);

    public static void Debug(string message)
    {
        if (TapASpireConfig.Current.DebugLogging)
            _logger.Info($"[DEBUG] {message}");
    }

    public static void Warn(string message) => _logger.Warn(message);

    public static void Error(string message) => _logger.Error(message);
}
