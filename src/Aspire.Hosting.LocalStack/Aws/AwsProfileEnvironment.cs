namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// Masks profile selections in a model, and the settings in the AppHost environment that would take its host processes to real AWS.
/// </summary>
internal sealed class AwsProfileEnvironment(Func<IEnumerable<string>> readInheritedNames, bool? ignoresNativeKeyCase = null)
{
    internal static AwsProfileEnvironment Process { get; } = new(static () => Environment.GetEnvironmentVariables().Keys.Cast<string>());

    /// <summary>Whether native environment variable names are case-insensitive, as on Windows.</summary>
    /// <remarks><see href="https://learn.microsoft.com/dotnet/api/system.environment.getenvironmentvariable#remarks">.NET environment lookup rules</see>.</remarks>
    internal bool IgnoresNativeKeyCase { get; } = ignoresNativeKeyCase ?? OperatingSystem.IsWindows();

    internal void Mask(IDictionary<string, object> variables)
    {
        // The configuration provider folds case and maps "__" to ":", but the process may inherit distinct spellings.
        // Empty each spelling so provider precedence does not depend on environment enumeration order.
        string[] inheritedNames = [.. readInheritedNames()];
        foreach (var key in variables.Keys.Concat(inheritedNames).Where(IsProfileKey).ToArray())
        {
            variables[key] = string.Empty;
        }

        // A value in the model is the workload's own choice. Every inherited spelling gets it, because they are one key for the process.
        var ignoresEndpoints = variables.FirstOrDefault(static variable => IsIgnoreEndpointsKey(variable.Key)).Value
            ?? bool.FalseString.ToLowerInvariant();
        foreach (var key in inheritedNames.Where(IsIgnoreEndpointsKey))
        {
            variables[key] = ignoresEndpoints;
        }

        variables[AwsSdkSettings.Profile] = string.Empty;
        variables[AwsSdkSettings.ProfileConfig] = string.Empty;
    }

    /// <summary>Removes every profile selection from the model of a container, which inherits none.</summary>
    internal static void Remove(IDictionary<string, object> variables)
    {
        foreach (var key in variables.Keys.Where(IsConfigurationKey).ToArray())
        {
            variables.Remove(key);
        }

        variables.Remove(AwsSdkSettings.Profile);
    }

    private bool IsProfileKey(string key) =>
        (IgnoresNativeKeyCase && string.Equals(key, AwsSdkSettings.Profile, StringComparison.OrdinalIgnoreCase)) || IsConfigurationKey(key);

    private static bool IsIgnoreEndpointsKey(string key) =>
        AwsSdkSettings.IsSameConfigurationKey(key, AwsSdkSettings.IgnoreConfiguredEndpointUrlsConfig);

    /// <summary>Whether .NET configuration takes a profile from the key.</summary>
    /// <remarks>NETCore.Setup binds both the current and legacy configuration keys to AWSOptions.Profile.</remarks>
    internal static bool IsConfigurationKey(string key) =>
        AwsSdkSettings.IsSameConfigurationKey(key, AwsSdkSettings.ProfileConfig)
        || AwsSdkSettings.IsSameConfigurationKey(key, AwsSdkSettings.LegacyProfileConfig);
}
