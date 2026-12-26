using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.LocalStack;

internal static class LocalStackLogLevelExtensions
{
    internal static string ToEnvironmentValue(this LogLevel level) => level switch
    {
        LogLevel.Trace => "trace",
        LogLevel.Debug => "debug",
        LogLevel.Information => "info",
        LogLevel.Warning => "warn",
        LogLevel.Error => "error",
        LogLevel.Critical => throw UnsupportedLevel(level),
        LogLevel.None => throw UnsupportedLevel(level),
        _ => throw UnsupportedLevel(level),
    };

    private static ArgumentOutOfRangeException UnsupportedLevel(LogLevel level) =>
        new(nameof(level), level, $"LocalStack does not support log level '{level}'. Use WithEnvironment(\"LS_LOG\", ...) for vendor-specific levels.");
}
