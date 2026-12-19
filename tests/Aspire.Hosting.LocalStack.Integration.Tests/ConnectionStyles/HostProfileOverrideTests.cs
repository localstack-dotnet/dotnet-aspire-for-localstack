using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Aspire.Hosting.LocalStack.Integration.Tests.ConnectionStyles;

[NotInParallel("IntegrationTests")]
public sealed class HostProfileOverrideTests
{
    [Test]
    [Timeout(120_000)]
    public Task Host_Process_Overrides_Both_Ambient_Profile_Selections(CancellationToken cancellationToken) =>
        CheckProfileOverridesAsync(alias: null, cancellationToken);

    [Test]
    [Arguments("AWS__PROFILE")]
    [Arguments("aws:Profile")]
    [Arguments("AWS__AWSProfileName")]
    [Timeout(120_000)]
    public Task Host_Process_Overrides_An_Ambient_Profile_Alias(string alias, CancellationToken cancellationToken) =>
        CheckProfileOverridesAsync(alias, cancellationToken);

    [Test]
    [Timeout(120_000)]
    public Task Profile_Check_Ignores_An_Unrelated_Malformed_Aws_Setting(CancellationToken cancellationToken) =>
        CheckProfileOverridesAsync("AWS__PROFILE", cancellationToken, malformedBufferSize: true);

    [Test]
    [Timeout(120_000)]
    public async Task Host_Process_Overrides_A_Mixed_Case_Native_Profile_On_Windows(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("This scenario verifies Windows process inheritance.");
        }

        await CheckProfileOverridesAsync(alias: null, cancellationToken, nativeProfileKey: "aWs_PrOfIlE");
    }

    private static async Task CheckProfileOverridesAsync(
        string? alias, CancellationToken cancellationToken, bool malformedBufferSize = false, string? nativeProfileKey = null)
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

            var appHost = typeof(HostProfileOverrideTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "ProfileAppHostAssemblyPath").Value
                ?? throw new InvalidOperationException("The profile AppHost path is missing.");
            var dotnetName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
            var dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../..", dotnetName));
            var control = CreateStart(ProbeWorkload.AssemblyPath, "--profile-check", controlReport);
            control.Environment["AWS_ACCESS_KEY_ID"] = "synthetic-env-id";
            control.Environment["AWS_SECRET_ACCESS_KEY"] = "synthetic-env-key";
            await Assert.That(await RunAsync(control, cancellationToken)).IsEqualTo(0)
                .Because("the isolated control probe finished");
            string[] expectedControl = ["set", "set", "env", "profile", "set"];
            await Assert.That(await File.ReadAllLinesAsync(controlReport, cancellationToken))
                .IsEquivalentTo(expectedControl, TUnit.Assertions.Enums.CollectionOrdering.Matching)
                .Because("NETCore.Setup resolves the named synthetic profile even with an ambient location marker");

            var start = CreateStart(appHost, "--profile-overrides", ProbeWorkload.AssemblyPath, report);
            await Assert.That(await RunAsync(start, cancellationToken)).IsEqualTo(0)
                .Because("the isolated AppHost and its probe finished");
            string[] expected = ["empty", "empty", "env", "env", "empty"];
            await Assert.That(await File.ReadAllLinesAsync(report, cancellationToken))
                .IsEquivalentTo(expected, TUnit.Assertions.Enums.CollectionOrdering.Matching)
                .Because("both profile selections are empty and both SDK credential paths use the injected environment");

            ProcessStartInfo CreateStart(params string[] arguments)
            {
                var process = CreateProfileProcess(dotnet, home.FullName, alias, malformedBufferSize, arguments);
                process.Environment[nativeProfileKey ?? "AWS_PROFILE"] = "marker";
                return process;
            }
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }

    private static ProcessStartInfo CreateProfileProcess(string dotnet, string home, string? alias, bool malformedBufferSize, string[] arguments)
    {
        var start = new ProcessStartInfo(dotnet)
        {
            UseShellExecute = false,
            WorkingDirectory = home,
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

        if (malformedBufferSize)
        {
            start.Environment["AWS__BufferSize"] = "not-an-integer";
        }

        foreach (var argument in alias is null ? arguments : [.. arguments, alias])
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    private static async Task<int> RunAsync(ProcessStartInfo start, CancellationToken cancellationToken)
    {
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the isolated profile process.");
        var drain = Task.WhenAll(child.StandardOutput.BaseStream.CopyToAsync(Stream.Null, cancellationToken),
            child.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellationToken));
        try
        {
            await child.WaitForExitAsync(cancellationToken);
            return child.ExitCode;
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync(CancellationToken.None);
            }

            await drain;
        }
    }
}
