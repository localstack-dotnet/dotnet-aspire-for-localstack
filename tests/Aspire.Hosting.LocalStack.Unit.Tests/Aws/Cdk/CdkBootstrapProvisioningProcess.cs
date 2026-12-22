using System.Diagnostics;
using System.Net.Sockets;
using Amazon;
using Amazon.Runtime.CredentialManagement;
using CdkApp = Amazon.CDK.App;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

/// <summary>Runs the real AWS subscriber with profile files and SDK settings owned by a single case.</summary>
internal static class CdkBootstrapProvisioningProcess
{
    internal const string Command = "--verify-cdk-bootstrap";
    internal const string WarmJsiiPackageCacheCommand = "--warm-jsii-package-cache";
    internal const string FailureDetailsFileName = "child-failure.txt";
    private const string CredentialsFileName = "credentials";
    private const string HomeDirectoryName = "home";
    private const string JsiiPackageCacheRootKey = "JSII_RUNTIME_PACKAGE_CACHE_ROOT";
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

    /// <summary>
    /// Extracting the CDK packages is slow on a Windows runner, and two extractions at once take minutes. Every process of
    /// the test run uses this one cache in the build output, for each target framework. The tests that start jsii share the
    /// <c>Jsii</c> <see cref="NotInParallelAttribute"/> key, and the frameworks run one after the other, so one process fills it.
    /// </summary>
    private static string JsiiPackageCachePath { get; } = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "jsii-package-cache"));

    [Before(HookType.Assembly)]
    public static void UseSharedJsiiPackageCache() => Environment.SetEnvironmentVariable(JsiiPackageCacheRootKey, JsiiPackageCachePath);

    internal static async Task VerifyAsync(string? existingStatus, string expectedChangeSet, bool failBootstrap)
    {
        var directory = Directory.CreateTempSubdirectory("bootstrap-dispatch-");
        try
        {
            var credentials = Path.Combine(directory.FullName, CredentialsFileName);
            var config = Path.Combine(directory.FullName, "config");
            await File.WriteAllTextAsync(credentials, string.Empty);
            await File.WriteAllTextAsync(config, string.Empty);
            var start = CreateStartInfo(Command);
            start.ArgumentList.Add(directory.FullName);
            start.ArgumentList.Add(existingStatus ?? string.Empty);
            start.ArgumentList.Add(expectedChangeSet);
            start.ArgumentList.Add(failBootstrap.ToString());
            // The SDK caches these paths on first profile access, so set them before the child starts.
            start.Environment["AWS_CONFIG_FILE"] = config;
            start.Environment["AWS_SHARED_CREDENTIALS_FILE"] = credentials;
            start.Environment["AWS_EC2_METADATA_DISABLED"] = "true";
            IsolateUserFolders(start, directory);
            await AssertSuccessfulExitAsync(start, failBootstrap, Path.Combine(directory.FullName, FailureDetailsFileName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Fills the shared jsii package cache before any case starts its own deadline.</summary>
    internal static async Task WarmJsiiPackageCacheAsync()
    {
        var directory = Directory.CreateTempSubdirectory("jsii-package-cache-warmup-");
        try
        {
            var start = CreateStartInfo(WarmJsiiPackageCacheCommand);
            IsolateUserFolders(start, directory);
            // This limit only stops a hung setup.
            var exitCode = await RunToExitAsync(start, TimeSpan.FromMinutes(5));
            if (exitCode != 0)
            {
                throw new InvalidOperationException($"Loading the CDK packages into the jsii package cache failed with exit code {exitCode}.");
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static int LoadCdkPackagesInChild()
    {
        // Creating an app makes jsii load the CDK packages, which extracts them into the package cache.
        _ = new CdkApp();
        return 0;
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

    internal static async Task AssertSuccessfulExitAsync(ProcessStartInfo start, bool failBootstrap, string? failureDetailsPath = null)
    {
        var exitCode = await RunToExitAsync(start, TimeSpan.FromSeconds(90));
        var result = (ChildResult)exitCode;
        var label = Enum.IsDefined(result) ? result.ToString() : "UnexpectedChildExit";
        var scenario = failBootstrap ? "BootstrapFailure" : "BootstrapDeployment";
        var details = failureDetailsPath is not null && File.Exists(failureDetailsPath)
            ? await File.ReadAllTextAsync(failureDetailsPath)
            : string.Empty;
        var because = details.Length > 0
            ? $"{scenario}: {label} (exit code {exitCode}): {details}"
            : $"{scenario}: {label} (exit code {exitCode})";
        await Assert.That(result).IsEqualTo(ChildResult.Success).Because(because);
    }

    private static void IsolateUserFolders(ProcessStartInfo start, DirectoryInfo directory)
    {
        var home = directory.CreateSubdirectory(HomeDirectoryName).FullName;
        start.Environment["HOME"] = home;
        start.Environment["USERPROFILE"] = home;
        start.Environment["APPDATA"] = home;
        start.Environment["LOCALAPPDATA"] = home;
        start.Environment["TMPDIR"] = directory.FullName;
        start.Environment["TMP"] = directory.FullName;
        start.Environment["TEMP"] = directory.FullName;
        // jsii keeps its package cache under the home or local app data folder, which is new for every child.
        start.Environment[JsiiPackageCacheRootKey] = JsiiPackageCachePath;
    }

    private static async Task<int> RunToExitAsync(ProcessStartInfo start, TimeSpan limit)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the CDK provisioning test process.");
        using var deadline = new CancellationTokenSource(limit);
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

        return process.ExitCode;
    }

    internal static async Task<int> RunInChildAsync(string directory, string? existingStatus, string expectedChangeSet, bool failBootstrap)
    {
        var stage = ChildResult.HomeIsolation;
        try
        {
            var home = OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("USERPROFILE")
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            await Assert.That(home).IsEqualTo(Path.Combine(directory, HomeDirectoryName)).Because("Child uses its test-owned home.");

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
        catch (Exception exception)
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory, FailureDetailsFileName),
                $"{exception.GetType().FullName}: {exception.Message}");
            return (int)stage;
        }
    }
}
