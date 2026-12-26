using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <summary>
/// Warns when the installed Lambda test tool cannot serve an event source outside us-east-1. Older versions sign every request to an
/// emulator for us-east-1, and the function then never runs without a word in its own log.
/// </summary>
internal sealed partial class LambdaTestToolWarning(Func<CancellationToken, Task<string?>> readInstalledVersion)
{
    private const string RegionOfOlderTools = "us-east-1";
    private static readonly Version FirstCorrectVersion = new(0, 17, 0);

    internal static LambdaTestToolWarning Default { get; } = new(ReadInstalledVersionAsync);

    /// <summary>Asks when the event source starts, because Aspire.Hosting.AWS has installed or updated the tool by then.</summary>
    internal void Watch(IDistributedApplicationBuilder builder, IResource poller, IAwsEmulatorBackend emulator, bool dynamoDbStreams)
    {
        // The queue URLs of LocalStack name the region, so it finds the queue whatever the signature says.
        if (!dynamoDbStreams && emulator is LocalStackResource)
        {
            return;
        }

        builder.Eventing.Subscribe<BeforeResourceStartedEvent>(poller, async (started, cancellationToken) =>
        {
            var region = emulator.Identity.Region;

            if (region == RegionOfOlderTools)
            {
                return;
            }

            var version = await readInstalledVersion(cancellationToken).ConfigureAwait(false);

            if (!Version.TryParse(version?.Split('-')[0], out var installed) || installed >= FirstCorrectVersion)
            {
                return;
            }

            // The dashboard shows the log of the event source, and the terminal shows the log of the AppHost.
            LogOldTool(started.Services.GetRequiredService<ResourceLoggerService>().GetLogger(poller), poller.Name, installed, region);
            LogOldTool(started.Services.GetRequiredService<ILogger<LambdaTestToolWarning>>(), poller.Name, installed, region);
        });
    }

    /// <summary>Returns <see langword="null"/> when the tool does not run. Aspire.Hosting.AWS reports a failed installation itself.</summary>
    private static async Task<string?> ReadInstalledVersionAsync(CancellationToken cancellationToken)
    {
        var fileName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var dotnet = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator)
            .Select(folder => Path.Combine(folder, fileName)).FirstOrDefault(File.Exists);

        if (dotnet is null)
        {
            return null;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(dotnet, ["lambda-test-tool", "info", "--format", "json"])
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode == 0 ? JsonNode.Parse(output)?["Version"]?.GetValue<string>() : null;
        }
        catch (Exception failure) when (failure is Win32Exception or JsonException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The event source '{EventSource}' cannot work in region '{Region}': the installed Lambda test tool {Installed} signs every request for us-east-1, so the Lambda function never runs. Ask for version 0.17.0 before the first Lambda function: builder.AddAWSLambdaServiceEmulator(new LambdaEmulatorOptions {{ OverrideMinimumInstallVersion = \"0.17.0\" }}). See docs/CONFIGURATION.md.")]
    private static partial void LogOldTool(ILogger logger, string eventSource, Version installed, string region);
}
