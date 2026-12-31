using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Floci;

internal static class FlociLogLevelExtensions
{
    internal static string ToEnvironmentValue(this LogLevel level) => level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Information => "INFO",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        LogLevel.Critical => "FATAL",
        LogLevel.None => "OFF",
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "The log level is not a defined value."),
    };
}
