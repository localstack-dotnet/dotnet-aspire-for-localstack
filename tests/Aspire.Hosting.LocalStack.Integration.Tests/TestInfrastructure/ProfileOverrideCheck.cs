using System.Diagnostics;
using System.Runtime.InteropServices;
using TUnit.Assertions.Enums;
using AssemblyMetadata = System.Reflection.AssemblyMetadataAttribute;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>
/// Starts the integration AppHost in a separate process with a test-owned ambient AWS profile, and checks that the
/// probe it starts resolves no profile of the developer and takes its credentials from the injected environment.
/// </summary>
internal static class ProfileOverrideCheck
{
    /// <summary>Runs the check with the profile selected through <c>AWS_PROFILE</c>, or through
    /// <paramref name="nativeProfileKey"/> when the platform matches environment names without case.</summary>
    internal static async Task RunAsync(
        string? alias, CancellationToken cancellationToken, string? nativeProfileKey = null)
    {
        if (nativeProfileKey is null && !OperatingSystem.IsLinux())
        {
            Skip.Test("This scenario verifies Linux process inheritance.");
        }

        var home = Directory.CreateTempSubdirectory("host-profile-overrides-");
        try
        {
            var config = Path.Combine(home.FullName, "config");
            var credentials = Path.Combine(home.FullName, "credentials");
            var controlReport = Path.Combine(home.FullName, "control-report");
            var report = Path.Combine(home.FullName, "report");
            await File.WriteAllTextAsync(config, string.Empty, cancellationToken);
            await File.WriteAllTextAsync(credentials, """
                [marker]
                aws_access_key_id = synthetic-named-id
                aws_secret_access_key = synthetic-named-key
                """, cancellationToken);

            var appHost = Metadata("ProfileAppHostAssemblyPath");
            var probe = Metadata("ProbeAssemblyPath");
            var dotnetName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
            var dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../..", dotnetName));
            var control = CreateStart(probe, "--profile-check", controlReport);
            control.Environment["AWS_ACCESS_KEY_ID"] = "synthetic-env-id";
            control.Environment["AWS_SECRET_ACCESS_KEY"] = "synthetic-env-key";
            var controlOutput = await RunAsync(control, cancellationToken);
            await Assert.That(controlOutput).IsEmpty()
                .Because("the isolated control probe finished");
            string[] expectedControl = ["set", "set", "env", "profile", "set"];
            var controlLines = await File.ReadAllLinesAsync(controlReport, cancellationToken);
            await Assert.That(controlLines)
                .IsEquivalentTo(expectedControl, CollectionOrdering.Matching)
                .Because("NETCore.Setup resolves the named synthetic profile even with an ambient location marker");

            var start = CreateStart(appHost, "--profile-overrides", probe, report);
            var output = await RunAsync(start, cancellationToken);
            await Assert.That(output).IsEmpty()
                .Because("the isolated AppHost and its probe finished");
            string[] expected = ["set", "empty", "env", "env", "empty"];
            var lines = await File.ReadAllLinesAsync(report, cancellationToken);
            await Assert.That(lines)
                .IsEquivalentTo(expected, CollectionOrdering.Matching)
                .Because("only the emulator's profile is selected and both SDK credential paths use the injected environment");

            ProcessStartInfo CreateStart(string assembly, params string[] arguments)
            {
                var process = CreateProfileProcess(dotnet, assembly, home.FullName, alias, arguments);
                process.Environment[nativeProfileKey ?? "AWS_PROFILE"] = "marker";
                return process;
            }
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }

    private static string Metadata(string key) =>
        typeof(ProfileOverrideCheck).Assembly.GetCustomAttributes(typeof(AssemblyMetadata), inherit: false)
            .OfType<AssemblyMetadata>().Single(attribute => attribute.Key == key).Value
        ?? throw new InvalidOperationException($"The {key} metadata is missing.");

    private static ProcessStartInfo CreateProfileProcess(
        string dotnet, string assembly, string home, string? alias, string[] arguments)
    {
        // Aspire starts a detached DCP process in the AppHost's working directory, and it can outlive the AppHost.
        // Windows cannot delete a directory that a running process uses, so the scratch directory is never one.
        var start = new ProcessStartInfo(dotnet)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(assembly),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("AWS_", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("AWS:", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("LOCALSTACK_", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(key);
        }

        start.Environment["HOME"] = home;
        start.Environment["AWS_CONFIG_FILE"] = Path.Combine(home, "config");
        start.Environment["AWS_SHARED_CREDENTIALS_FILE"] = Path.Combine(home, "credentials");
        start.Environment["AWS_EC2_METADATA_DISABLED"] = "true";
        start.Environment[alias ?? "AWS__Profile"] = "marker";
        start.Environment["AWS:ProfilesLocation"] = "::profile-location-marker::";

        if (alias == "AWS__AWSProfileName")
        {
            start.Environment["AWS__Profile"] = string.Empty;
        }

        start.ArgumentList.Add(assembly);
        foreach (var argument in alias is null ? arguments : [.. arguments, alias])
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    /// <summary>
    /// Gives an empty text on success, and otherwise the exit code with the exceptions that .NET reported. The rest of the output stays
    /// hidden, because the process inherits the environment of the machine.
    /// </summary>
    private static async Task<string> RunAsync(ProcessStartInfo start, CancellationToken cancellationToken)
    {
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the isolated profile process.");
        var drain = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null, cancellationToken);
        var errors = child.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await child.WaitForExitAsync(cancellationToken);
            var written = await errors;
            var exceptions = written.Split('\n').Where(static line => line.StartsWith("Unhandled exception", StringComparison.Ordinal)
                || line.StartsWith(" ---> ", StringComparison.Ordinal));
            return child.ExitCode is 0 ? string.Empty : $"exit code {child.ExitCode}: {string.Join('\n', exceptions)}";
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync(CancellationToken.None);
            }

            await Task.WhenAll(drain, errors);
        }
    }
}
