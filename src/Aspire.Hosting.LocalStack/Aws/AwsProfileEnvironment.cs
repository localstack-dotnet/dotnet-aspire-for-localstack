using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// Masks profile selections in a model, and the settings in the AppHost environment that would take its host processes to real AWS.
/// </summary>
internal sealed class AwsProfileEnvironment(Func<IEnumerable<string>> readInheritedNames, bool? ignoresNativeKeyCase = null)
{
    /// <summary>The base of every app that Aspire's JavaScript integration adds. This package does not reference that integration.</summary>
    internal const string JavaScriptAppResource = "Aspire.Hosting.JavaScript.JavaScriptAppResource";

    internal static AwsProfileEnvironment Process { get; } = new(static () => Environment.GetEnvironmentVariables().Keys.Cast<string>());

    /// <summary>Whether native environment variable names are case-insensitive, as on Windows.</summary>
    /// <remarks><see href="https://learn.microsoft.com/dotnet/api/system.environment.getenvironmentvariable#remarks">.NET environment lookup rules</see>.</remarks>
    internal bool IgnoresNativeKeyCase { get; } = ignoresNativeKeyCase ?? OperatingSystem.IsWindows();

    /// <summary>Takes away every profile selection that would decide the keys of the resource's program.</summary>
    internal void Mask(IDictionary<string, object> variables, IResource? resource)
    {
        string[] inheritedNames = [.. readInheritedNames()];

        // An empty value is the workload's own choice against a profile and stays.
        foreach (var key in variables.Keys.Where(key => IsNativeProfileKey(key) && variables[key] is not string { Length: 0 }).ToArray())
        {
            variables.Remove(key);
        }

        // boto3 and the AWS CLI look for a profile with an empty name and stop, so any other program gets the empty value only
        // where it would inherit a profile. AWS_DEFAULT_PROFILE stays: both read it and still take the keys from the environment,
        // and an empty AWS_PROFILE next to it would stop the AWS CLI.
        if (ReadsEmptyProfileAsNone(resource))
        {
            variables[AwsSdkSettings.Profile] = string.Empty;
        }

        foreach (var key in inheritedNames.Where(IsNativeProfileKey))
        {
            variables[key] = string.Empty;
        }

        // The configuration provider folds case and maps "__" to ":", but the process may inherit distinct spellings.
        // Empty each spelling so provider precedence does not depend on environment enumeration order.
        foreach (var key in variables.Keys.Concat(inheritedNames).Where(IsConfigurationKey).ToArray())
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

        // The workload can also have a profile in its own settings file, which the AppHost does not see.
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

    /// <summary>
    /// Whether the program is a .NET project or a JavaScript app of Aspire. Both can bring a profile of their own, from a launch
    /// profile or a <c>.env</c> file, which gives way to a variable that exists, also to an empty one.
    /// </summary>
    private static bool ReadsEmptyProfileAsNone(IResource? resource) => resource is IDotnetProgramResource
        || (resource is not null && CommunityToolkitTypes.IsOrDerivesFrom(resource, JavaScriptAppResource));

    private bool IsNativeProfileKey(string key) =>
        string.Equals(key, AwsSdkSettings.Profile, IgnoresNativeKeyCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool IsIgnoreEndpointsKey(string key) =>
        AwsSdkSettings.IsSameConfigurationKey(key, AwsSdkSettings.IgnoreConfiguredEndpointUrlsConfig);

    /// <summary>Whether .NET configuration takes a profile from the key.</summary>
    /// <remarks>NETCore.Setup binds both the current and legacy configuration keys to AWSOptions.Profile.</remarks>
    internal static bool IsConfigurationKey(string key) =>
        AwsSdkSettings.IsSameConfigurationKey(key, AwsSdkSettings.ProfileConfig)
        || AwsSdkSettings.IsSameConfigurationKey(key, AwsSdkSettings.LegacyProfileConfig);
}
