using Amazon;
using Amazon.Runtime;
using Amazon.Runtime.Credentials;

namespace Aspire.Hosting.LocalStack.Integration.Probe;

/// <summary>Measures the two resolution paths without sending a request or returning credential material.</summary>
internal static class ProfileIdentityCheck
{
    internal static async Task WriteReportAsync(string reportPath, string? alias)
    {
        var home = Path.GetDirectoryName(reportPath)
            ?? throw new InvalidOperationException("The profile check needs an isolated report directory.");
        var configPath = Environment.GetEnvironmentVariable("AWS_CONFIG_FILE");
        var credentialsPath = Environment.GetEnvironmentVariable("AWS_SHARED_CREDENTIALS_FILE");
        var areFilesOfTheCheck = configPath == Path.Combine(home, "config") && credentialsPath == Path.Combine(home, "credentials");
        var areFilesOfTheEmulator = Path.GetFileName(configPath)?.StartsWith("aws-config.", StringComparison.Ordinal) == true
            && Path.GetFileName(credentialsPath)?.StartsWith("aws-credentials.", StringComparison.Ordinal) == true;

        if ((!areFilesOfTheCheck && !areFilesOfTheEmulator)
            || Environment.GetEnvironmentVariable("AWS_EC2_METADATA_DISABLED") != "true"
            || !File.Exists(configPath) || !File.Exists(credentialsPath))
        {
            throw new InvalidOperationException("Only the profile check's isolated files and the emulator's are allowed.");
        }

        AWSConfigs.DisableLegacyPersistenceStore = true;
        AWSConfigs.AWSProfilesLocation = credentialsPath;
        using var configuration = new ConfigurationManager();
        configuration.AddEnvironmentVariables();
        var options = configuration.GetAWSOptions();
        options.ProfilesLocation = credentialsPath;
        var core = await DefaultAWSCredentialsIdentityResolver.GetCredentialsAsync().ConfigureAwait(false);
        var setup = options.GetCredentials();
        var exactKey = alias ?? "AWS__Profile";
        var configurationKey = exactKey.Replace("__", ":", StringComparison.Ordinal);

        await File.WriteAllLinesAsync(reportPath,
        [
            Selection(Environment.GetEnvironmentVariable("AWS_PROFILE")),
            Selection(configuration[configurationKey]),
            CredentialSource(core),
            CredentialSource(setup),
            Selection(Environment.GetEnvironmentVariable(exactKey)),
        ]).ConfigureAwait(false);
    }

    private static string Selection(string? value) => value switch
    {
        "" => "empty",
        null => "absent",
        _ => "set",
    };

    private static string CredentialSource(AWSCredentials credentials) => credentials switch
    {
        EnvironmentVariablesAWSCredentials => "env",
        BasicAWSCredentials => "profile",
        _ => "unexpected",
    };
}
