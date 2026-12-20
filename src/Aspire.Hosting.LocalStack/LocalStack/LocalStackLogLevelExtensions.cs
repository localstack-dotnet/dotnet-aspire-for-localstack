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
        LogLevel.Critical => throw new ArgumentOutOfRangeException(
            nameof(level), level, "LocalStack does not support log level 'Critical'. Use WithEnvironment(\"LS_LOG\", ...) for vendor-specific levels."),
        LogLevel.None => throw new ArgumentOutOfRangeException(
            nameof(level), level, "LocalStack does not support log level 'None'. Use WithEnvironment(\"LS_LOG\", ...) for vendor-specific levels."),
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "The log level is not a defined value."),
    };
}
