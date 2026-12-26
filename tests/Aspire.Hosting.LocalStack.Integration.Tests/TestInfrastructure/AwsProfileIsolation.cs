using Amazon.Runtime.CredentialManagement;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>
/// Gives the whole test session empty AWS shared profile files of its own, and no selected profile. The AWS hosting integration validates any
/// visible AWS profile against the real STS endpoint when AWS provisioning or a Lambda function is registered, so a
/// developer's own <c>~/.aws</c> files must never be visible to a scenario. The SDK reads both locations once, at its
/// first profile access, and caches them, so the files are selected before any test runs.
/// </summary>
internal static class AwsProfileIsolation
{
    internal const string CredentialsFileVariable = "AWS_SHARED_CREDENTIALS_FILE";
    internal const string ConfigFileVariable = "AWS_CONFIG_FILE";
    private const string ProfileVariable = "AWS_PROFILE";
    private const string DefaultProfileVariable = "AWS_DEFAULT_PROFILE";

    private const string CredentialsFileName = "credentials";
    private const string ConfigFileName = "config";

    private static (string Name, string? Value)[] _previousVariables = [];
    private static string? _previousProfilesLocation;
    private static bool _previousLegacyStoreDisabled;
    private static DirectoryInfo? _directory;

    /// <summary>The directory that owns this session's profile files; <see langword="null"/> before the session starts.</summary>
    internal static string? DirectoryPath => _directory?.FullName;

    /// <summary>The empty credentials file the session selected; <see langword="null"/> before the session starts.</summary>
    internal static string? CredentialsFile => _directory is null ? null : Path.Combine(_directory.FullName, CredentialsFileName);

    [Before(TestSession)]
    public static async Task PinAwsProfileFiles(CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("aspire-aws-profile-");
        _directory = directory;
        var credentials = Path.Combine(directory.FullName, CredentialsFileName);
        var config = Path.Combine(directory.FullName, ConfigFileName);
        await File.WriteAllTextAsync(credentials, string.Empty, cancellationToken);
        await File.WriteAllTextAsync(config, string.Empty, cancellationToken);

        _previousVariables =
        [
            (CredentialsFileVariable, Environment.GetEnvironmentVariable(CredentialsFileVariable)),
            (ConfigFileVariable, Environment.GetEnvironmentVariable(ConfigFileVariable)),
            (ProfileVariable, Environment.GetEnvironmentVariable(ProfileVariable)),
            (DefaultProfileVariable, Environment.GetEnvironmentVariable(DefaultProfileVariable)),
        ];
        Environment.SetEnvironmentVariable(ProfileVariable, null);
        Environment.SetEnvironmentVariable(DefaultProfileVariable, null);
        Environment.SetEnvironmentVariable(CredentialsFileVariable, credentials);
        Environment.SetEnvironmentVariable(ConfigFileVariable, config);

        // The variables only count while the SDK has not read its profile locations yet. The profiles location still
        // redirects the credentials file afterwards, and the encrypted .NET SDK store, which a Windows machine may
        // fill, would otherwise list profiles of its own.
        _previousProfilesLocation = AWSConfigs.AWSProfilesLocation;
        _previousLegacyStoreDisabled = AWSConfigs.DisableLegacyPersistenceStore;
        AWSConfigs.AWSProfilesLocation = credentials;
        AWSConfigs.DisableLegacyPersistenceStore = true;

        // This is the first access. Without it, a test that gives the process a synthetic identity could be the first, and
        // every client of the test process would keep the region of that profile.
        _ = new CredentialProfileStoreChain().ListProfiles();
    }

    [After(TestSession)]
    public static void RestoreAwsProfileFiles()
    {
        foreach (var (name, value) in _previousVariables)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        AWSConfigs.AWSProfilesLocation = _previousProfilesLocation;
        AWSConfigs.DisableLegacyPersistenceStore = _previousLegacyStoreDisabled;
        _directory?.Delete(recursive: true);
        _directory = null;
    }
}
