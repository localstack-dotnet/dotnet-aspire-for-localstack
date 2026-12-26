using Amazon.Runtime.CredentialManagement;
using SdkSettings = Amazon.AWSConfigs;

namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

/// <summary>
/// Keeps the cloud settings of the shell that starts a test host out of every test: its variables, its AWS profiles, its Azure sign-in and
/// its proxy. A developer's own identity can otherwise reach a test, and the AWS hosting integration checks any profile that it finds
/// against the real STS endpoint.
/// </summary>
internal static class ShellEnvironment
{
    internal const string CredentialsFileVariable = "AWS_SHARED_CREDENTIALS_FILE";
    internal const string ConfigFileVariable = "AWS_CONFIG_FILE";

    private static readonly string[] CloudPrefixes = ["AWS_", "AZURE_", "ARM_", "OTEL_", "LOCALSTACK_"];
    private static DirectoryInfo? _directory;

    /// <summary>The empty file that serves as both AWS profile files; <see langword="null"/> before the session starts.</summary>
    internal static string? ProfileFile => _directory is null ? null : Path.Combine(_directory.FullName, "aws-profiles");

    [Before(TestSession)]
    public static async Task KeepOutside(CancellationToken cancellationToken)
    {
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(IsCloudSetting))
        {
            Environment.SetEnvironmentVariable(name, null);
        }

        _directory = Directory.CreateTempSubdirectory("shell-environment-");
        await File.WriteAllTextAsync(ProfileFile!, string.Empty, cancellationToken);
        Environment.SetEnvironmentVariable(CredentialsFileVariable, ProfileFile);
        Environment.SetEnvironmentVariable(ConfigFileVariable, ProfileFile);
        Environment.SetEnvironmentVariable("AWS_EC2_METADATA_DISABLED", "true");
        Environment.SetEnvironmentVariable("AZURE_CONFIG_DIR", _directory.CreateSubdirectory("azure").FullName);

        // One spelling, because a program reads no_proxy first, and the NO_PROXY that a test gives to its own program would not count.
        var exceptions = Environment.GetEnvironmentVariable("no_proxy") ?? Environment.GetEnvironmentVariable("NO_PROXY");
        Environment.SetEnvironmentVariable("no_proxy", null);
        Environment.SetEnvironmentVariable("NO_PROXY", $"127.0.0.1,localhost,::1,{exceptions}".TrimEnd(','));

        // The variables only count while the SDK has not read its profile locations yet. The profiles location still
        // redirects the credentials file afterwards, and the encrypted .NET SDK store, which a Windows machine may
        // fill, would otherwise list profiles of its own.
        SdkSettings.AWSProfilesLocation = ProfileFile;
        SdkSettings.DisableLegacyPersistenceStore = true;

        // This is the first access. Without it, a test that gives the process a synthetic identity could be the first, and
        // every client of the test process would keep the region of that profile.
        _ = new CredentialProfileStoreChain().ListProfiles();
    }

    [After(TestSession)]
    public static void Clean()
    {
        _directory?.Delete(recursive: true);
        _directory = null;
    }

    /// <summary>
    /// Whether a variable of the shell configures a cloud or an emulator, in any case, because .NET reads <c>Azure__TenantId</c> as well.
    /// A run gives the token and the <c>LOCALSTACK_TEST_</c> settings to the tests on purpose.
    /// </summary>
    internal static bool IsCloudSetting(string name) =>
        Array.Exists(CloudPrefixes, prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        && name is not "LOCALSTACK_AUTH_TOKEN" && !name.StartsWith("LOCALSTACK_TEST_", StringComparison.Ordinal);
}
