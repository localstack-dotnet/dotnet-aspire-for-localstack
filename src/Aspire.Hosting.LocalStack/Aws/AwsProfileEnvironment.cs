namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// Replaces profile selections in a model, and the settings in the AppHost environment that would take its host processes to real AWS.
/// </summary>
internal sealed class AwsProfileEnvironment(Func<IEnumerable<string>> readInheritedNames, bool? ignoresNativeKeyCase = null)
{
    internal static AwsProfileEnvironment Process { get; } = new(static () => Environment.GetEnvironmentVariables().Keys.Cast<string>());

    /// <summary>Whether native environment variable names are case-insensitive, as on Windows.</summary>
    /// <remarks><see href="https://learn.microsoft.com/dotnet/api/system.environment.getenvironmentvariable#remarks">.NET environment lookup rules</see>.</remarks>
    internal bool IgnoresNativeKeyCase { get; } = ignoresNativeKeyCase ?? OperatingSystem.IsWindows();

    /// <summary>
    /// Gives a host process the files and the profile of the emulator in place of every profile that the developer has. A file that the
    /// workload names itself stays: the caller has refused it where the connection style does not allow it. A container gets no files, because
    /// it inherits no profile; the ones in its model go.
    /// </summary>
    internal void Use(IDictionary<string, object> variables, EmulatorAwsFiles? files)
    {
        if (files is null)
        {
            Remove(variables);
            return;
        }

        string[] inheritedNames = [.. readInheritedNames()];
        Set(AwsSdkSettings.Profile, EmulatorAwsFiles.ProfileName);
        Set(AwsSdkSettings.DefaultProfile, EmulatorAwsFiles.ProfileName);
        Set(AwsSdkSettings.ConfigFile, FindValue(variables, AwsSdkSettings.ConfigFile) ?? files.Config);
        Set(AwsSdkSettings.CredentialsFile, FindValue(variables, AwsSdkSettings.CredentialsFile) ?? files.Credentials);

        // Written only where there is one: boto3 and the JavaScript SDK take an empty value for a Bedrock token too, so it would break the
        // Bedrock calls of everybody else.
        foreach (var key in variables.Keys.Concat(inheritedNames)
            .Where(key => AwsSdkSettings.BringsAnIdentity(key, NativeKeyComparison) || IsSameName(key, AwsSdkSettings.CredentialExpiration)).ToArray())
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

        // The workload can also have a profile in its own settings file, which the AppHost does not see. On Windows the .NET SDK looks
        // for it in the store of the AWS Toolkit first, and no variable moves that store.
        variables[AwsSdkSettings.ProfileConfig] = string.Empty;

        void Set(string name, object value)
        {
            // On Windows every spelling is one name for the process.
            foreach (var key in variables.Keys.Concat(inheritedNames).Where(key => IsSameName(key, name)).ToArray())
            {
                variables[key] = value;
            }

            variables[name] = value;
        }
    }

    /// <summary>The value that the workload itself has for a native name, under any spelling that is the same name for its process.</summary>
    internal object? FindValue(IDictionary<string, object> variables, string name) =>
        variables.FirstOrDefault(variable => IsSameName(variable.Key, name)).Value;

    private static void Remove(IDictionary<string, object> variables)
    {
        foreach (var key in variables.Keys.Where(IsConfigurationKey).ToArray())
        {
            variables.Remove(key);
        }

        variables.Remove(AwsSdkSettings.Profile);
    }

    private StringComparison NativeKeyComparison => IgnoresNativeKeyCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private bool IsSameName(string left, string right) => string.Equals(left, right, NativeKeyComparison);

    private static bool IsIgnoreEndpointsKey(string key) =>
        AwsSdkSettings.IsSameConfigurationKey(key, AwsSdkSettings.IgnoreConfiguredEndpointUrlsConfig);

    /// <summary>Whether .NET configuration takes a profile from the key.</summary>
    /// <remarks>NETCore.Setup binds both the current and legacy configuration keys to AWSOptions.Profile.</remarks>
    internal static bool IsConfigurationKey(string key) =>
        AwsSdkSettings.IsSameConfigurationKey(key, AwsSdkSettings.ProfileConfig)
        || AwsSdkSettings.IsSameConfigurationKey(key, AwsSdkSettings.LegacyProfileConfig);
}
