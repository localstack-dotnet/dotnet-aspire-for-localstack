using System.Diagnostics;
using System.Net.Sockets;
using Amazon;
using Amazon.Runtime.CredentialManagement;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

/// <summary>Runs the real AWS subscriber with profile files and SDK settings owned by a single case.</summary>
internal static class CdkBootstrapProvisioningProcess
{
    internal const string Command = "--verify-cdk-bootstrap";
    private const string CredentialsFileName = "credentials";
    private const string HomeDirectoryName = "home";
    private static readonly string[] RuntimeEnvironmentKeys =
    [
        "PATH", "PATHEXT", "SystemRoot",
        "DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT_X86", "DOTNET_ROOT_ARM64", "DOTNET_ROOT_ARM", "DOTNET_ROOT(x86)",
    ];

    internal enum ChildResult
    {
        Success = 0,
        HostStartup = 10,
        BeforeStartTimeout = 11,
        HomeIsolation,
        EmptyAwsProfiles,
        BeforeStart,
        FailedDependents,
        SuccessfulDeploys,
        SyntheticParentVariableMissing,
        SyntheticParentVariableInherited,
    }

    internal static async Task VerifyAsync(string? existingStatus, string expectedChangeSet, bool failBootstrap)
    {
        var directory = Directory.CreateTempSubdirectory("bootstrap-dispatch-");
        try
        {
            var credentials = Path.Combine(directory.FullName, CredentialsFileName);
            var config = Path.Combine(directory.FullName, "config");
            await File.WriteAllTextAsync(credentials, string.Empty);
            await File.WriteAllTextAsync(config, string.Empty);
            var home = directory.CreateSubdirectory(HomeDirectoryName).FullName;

            var start = CreateStartInfo(Command);
            start.ArgumentList.Add(directory.FullName);
            start.ArgumentList.Add(existingStatus ?? string.Empty);
            start.ArgumentList.Add(expectedChangeSet);
            start.ArgumentList.Add(failBootstrap.ToString());
            // The SDK caches these paths on first profile access, so set them before the child starts.
            start.Environment["AWS_CONFIG_FILE"] = config;
            start.Environment["AWS_SHARED_CREDENTIALS_FILE"] = credentials;
            start.Environment["AWS_EC2_METADATA_DISABLED"] = "true";
            start.Environment["HOME"] = home;
            start.Environment["USERPROFILE"] = home;
            start.Environment["APPDATA"] = home;
            start.Environment["LOCALAPPDATA"] = home;
            start.Environment["TMPDIR"] = directory.FullName;
            start.Environment["TMP"] = directory.FullName;
            start.Environment["TEMP"] = directory.FullName;
            await AssertSuccessfulExitAsync(start, failBootstrap);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static ProcessStartInfo CreateStartInfo(string command)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Could not locate the test host executable.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        start.Environment.Clear();
        foreach (var key in RuntimeEnvironmentKeys)
        {
            if (Environment.GetEnvironmentVariable(key) is { } value)
            {
                start.Environment[key] = value;
            }
        }

        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(typeof(CdkBootstrapProvisioningProcess).Assembly.Location);
        }

        start.ArgumentList.Add(command);
        return start;
    }

    internal static async Task AssertSuccessfulExitAsync(ProcessStartInfo start, bool failBootstrap)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the CDK provisioning test process.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        // The process exit code is the entire protocol; neither output stream is trusted.
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
        var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
            await Task.WhenAll(output, errors);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }

        var result = (ChildResult)process.ExitCode;
        var label = Enum.IsDefined(result) ? result.ToString() : "UnexpectedChildExit";
        var scenario = failBootstrap ? "BootstrapFailure" : "BootstrapDeployment";
        await Assert.That(result == ChildResult.Success).IsTrue().Because($"{scenario}: {label}");
    }

    internal static async Task<int> RunInChildAsync(string directory, string? existingStatus, string expectedChangeSet, bool failBootstrap)
    {
        var stage = ChildResult.HomeIsolation;
        try
        {
            var home = OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("USERPROFILE")
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            await Assert.That(string.Equals(home, Path.Combine(directory, HomeDirectoryName), StringComparison.Ordinal))
                .IsTrue().Because("Child uses its test-owned home.");

            stage = ChildResult.EmptyAwsProfiles;
            // Reserve a port without listening. An unexpected SDK call is refused, and cannot reach another listener.
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            var address = socket.LocalEndPoint as IPEndPoint ?? throw new InvalidOperationException("The SDK guard socket did not bind.");
            var endpoint = new UriBuilder(Uri.UriSchemeHttp, address.Address.ToString(), address.Port).Uri;
            Environment.SetEnvironmentVariable("AWS_ENDPOINT_URL", endpoint.AbsoluteUri);
            AWSConfigs.AWSProfilesLocation = Path.Combine(directory, CredentialsFileName);
            AWSConfigs.DisableLegacyPersistenceStore = true;
            await Assert.That(new CredentialProfileStoreChain().ListProfiles().Count).IsEqualTo(0);

            stage = ChildResult.HostStartup;
            await CdkBootstrapProvisioningTests.VerifyProvisioningAsync(
                directory, endpoint, existingStatus, expectedChangeSet, failBootstrap, next => stage = next);
            return (int)ChildResult.Success;
        }
        catch (Exception)
        {
            return (int)stage;
        }
    }
}
