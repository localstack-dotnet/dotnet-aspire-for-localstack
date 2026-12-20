namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>Masks profile selections in a model and in the AppHost environment that its host processes inherit.</summary>
internal sealed class AwsProfileEnvironment(Func<IEnumerable<string>> readInheritedNames, bool? ignoresNativeKeyCase = null)
{
    private static readonly string ProfileConfigurationKey = NormalizeConfigurationKey(AwsSdkSettings.ProfileConfig);
    private static readonly string LegacyProfileConfigurationKey = NormalizeConfigurationKey(AwsSdkSettings.LegacyProfileConfig);

    internal static AwsProfileEnvironment Process { get; } = new(static () => Environment.GetEnvironmentVariables().Keys.Cast<string>());

    /// <summary>Whether native environment variable names are case-insensitive, as on Windows.</summary>
    /// <remarks><see href="https://learn.microsoft.com/dotnet/api/system.environment.getenvironmentvariable#remarks">.NET environment lookup rules</see>.</remarks>
    internal bool IgnoresNativeKeyCase { get; } = ignoresNativeKeyCase ?? OperatingSystem.IsWindows();

    internal void Mask(IDictionary<string, object> variables)
    {
        // The configuration provider folds case and maps "__" to ":", but the process may inherit distinct spellings.
        // Empty each spelling so provider precedence does not depend on environment enumeration order.
        foreach (var key in variables.Keys.Concat(readInheritedNames()).Where(IsProfileKey).ToArray())
        {
            variables[key] = string.Empty;
        }

        variables[AwsSdkSettings.Profile] = string.Empty;
        variables[AwsSdkSettings.ProfileConfig] = string.Empty;
    }

    private bool IsProfileKey(string key)
    {
        if (IgnoresNativeKeyCase && string.Equals(key, AwsSdkSettings.Profile, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // NETCore.Setup binds both the current and legacy configuration keys to AWSOptions.Profile.
        var configurationKey = NormalizeConfigurationKey(key);
        return string.Equals(configurationKey, ProfileConfigurationKey, StringComparison.OrdinalIgnoreCase)
            || string.Equals(configurationKey, LegacyProfileConfigurationKey, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeConfigurationKey(string key) => key.Replace("__", ":", StringComparison.Ordinal);
}
