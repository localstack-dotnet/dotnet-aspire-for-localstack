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
        var configPath = Path.Combine(home, "config");
        var credentialsPath = Path.Combine(home, "credentials");
        if (Environment.GetEnvironmentVariable("AWS_CONFIG_FILE") != configPath
            || Environment.GetEnvironmentVariable("AWS_SHARED_CREDENTIALS_FILE") != credentialsPath
            || Environment.GetEnvironmentVariable("AWS_EC2_METADATA_DISABLED") != "true"
            || new FileInfo(configPath) is not { Exists: true, Length: 0 }
            || !File.Exists(credentialsPath))
        {
            throw new InvalidOperationException("Only the profile check's isolated files are allowed.");
        }

        AWSConfigs.DisableLegacyPersistenceStore = true;
        AWSConfigs.AWSProfilesLocation = credentialsPath;
        using var configuration = new ConfigurationManager();
        configuration.AddEnvironmentVariables();
        // Keep the SDK's profile binding, without letting unrelated client settings affect this check.
        using var profileConfiguration = new ConfigurationManager
        {
            ["AWS:Profile"] = configuration["AWS:Profile"],
            ["AWS:AWSProfileName"] = configuration["AWS:AWSProfileName"],
        };
        var options = profileConfiguration.GetAWSOptions();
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
