using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <summary>Registers a workload's connection settings once, as one deferred environment callback, and logs why.</summary>
internal static partial class AwsWorkloadAutoWire
{
    internal const string OverrideReason = "override";

    internal static void ConnectionStyle(IResource resource, AwsAutoWireContext context, string reason)
    {
        var workload = (IResourceWithEnvironment)resource;
        var emulator = context.Emulator;
        var profiles = context.Profiles;
        var style = AwsConnectionSettings.SelectStyle(workload, emulator);
        var styleReason = workload.HasAnnotationOfType<AwsConnectionStyleAnnotation>() ? OverrideReason : reason;
        context.Builder.CreateResourceBuilder(workload).WithEnvironment(environment =>
            AwsConnectionSettings.ApplyAsync(environment, style, emulator, profiles));

        if (context.Logs?.GetLogger(workload) is { } logger)
        {
            LogConnectionStyle(logger, emulator.Name, style, styleReason);
        }
    }

    internal static void LocalTool(IResource resource, AwsAutoWireContext context, string reason)
    {
        var tool = (IResourceWithEnvironment)resource;
        var emulator = context.Emulator;
        var profiles = context.Profiles;
        context.Builder.CreateResourceBuilder(tool).WithEnvironment(environment =>
            AwsConnectionSettings.ApplyLocalToolAsync(environment, emulator, profiles));

        if (context.Logs?.GetLogger(tool) is { } logger)
        {
            LogLocalTool(logger, emulator.Name, reason);
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Auto-wired to the AWS cloud emulator '{Emulator}' with the {Style} connection style ({Reason}).")]
    private static partial void LogConnectionStyle(ILogger logger, string emulator, AwsConnectionStyle style, string reason);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Auto-wired to the AWS cloud emulator '{Emulator}' with its credentials and region and no endpoint ({Reason}).")]
    private static partial void LogLocalTool(ILogger logger, string emulator, string reason);
}
