namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Read-only inspection that rejects real public Azure endpoints and developer-fallback credential
/// selections on workloads while an Azure cloud emulator is enabled.
/// </summary>
internal static class AzureIdentitySentinel
{
    private static readonly string[] ForbiddenPublicAzureHosts =
    [
        "management.azure.com",
        "login.microsoftonline.com",
        "login.windows.net",
        "graph.windows.net",
        "graph.microsoft.com",
    ];

    private static readonly string[] ForbiddenPublicAzureSuffixes =
    [
        ".blob.core.windows.net",
        ".queue.core.windows.net",
        ".table.core.windows.net",
        ".dfs.core.windows.net",
        ".vault.azure.net",
        ".servicebus.windows.net",
        ".azconfig.io",
        ".documents.azure.com",
    ];

    private static readonly string[] ForbiddenFallbackCredentials =
    [
        "EnvironmentCredential",
        "prod",
        "AzureCliCredential",
        "AzureDeveloperCliCredential",
        "AzurePowerShellCredential",
        "VisualStudioCredential",
        "VisualStudioCodeCredential",
        "InteractiveBrowserCredential",
        "SharedTokenCacheCredential",
        "dev",
    ];

    internal static void InspectEnvironment(
        string resourceName,
        IReadOnlyDictionary<string, object> environmentVariables,
        bool isContainer,
        bool inheritsAppHostEnvironment = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
        ArgumentNullException.ThrowIfNull(environmentVariables);

        var platformKeyComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var hasShadowingTokenCredentials = false;
        foreach (var (key, value) in environmentVariables)
        {
            if (IsAwsOrUnrelatedKey(key))
            {
                continue;
            }

            if (string.Equals(key, WorkloadIdentity.TokenCredentialsKey, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(key, WorkloadIdentity.TokenCredentialsKey, platformKeyComparison))
                {
                    hasShadowingTokenCredentials = true;
                }

                if (value is string selectorText && !string.IsNullOrWhiteSpace(selectorText))
                {
                    ValidateTokenCredentialsSelector(resourceName, key, selectorText);
                }

                continue;
            }

            if (value is not string text || string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (IsAzureIdentityKey(key))
            {
                var scope = isContainer ? "container" : "host resource";
                throw new DistributedApplicationException(
                    $"Azure identity sentinel rejected foreign Azure credential setting '{key}' on {scope} '{resourceName}'.");
            }

            if (IsAzureEndpointBearingKey(key))
            {
                ValidateNoPublicAzureDestination(resourceName, key, text);
            }
        }

        // Only resources launched by DCP as host executables inherit AppHost environment variables.
        // Check the effective inherited selector when no platform-matching model key shadows it.
        if (inheritsAppHostEnvironment && !hasShadowingTokenCredentials)
        {
            var inheritedSelector = Environment.GetEnvironmentVariable(WorkloadIdentity.TokenCredentialsKey);
            if (!string.IsNullOrWhiteSpace(inheritedSelector))
            {
                ValidateTokenCredentialsSelector(resourceName, WorkloadIdentity.TokenCredentialsKey, inheritedSelector);
            }
        }
    }

    internal static bool IsForbiddenPublicAzureHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        if (ForbiddenPublicAzureHosts.Any(forbidden => string.Equals(host, forbidden, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return ForbiddenPublicAzureSuffixes.Any(suffix => host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    private static void ValidateTokenCredentialsSelector(string resourceName, string key, string value)
    {
        if (ForbiddenFallbackCredentials.Any(forbidden => string.Equals(value, forbidden, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DistributedApplicationException(
                $"Azure identity sentinel rejected developer-fallback credential selection in '{key}' on resource '{resourceName}'.");
        }
    }

    private static void ValidateNoPublicAzureDestination(string resourceName, string key, string rawValue)
    {
        if (Uri.TryCreate(rawValue, UriKind.Absolute, out var uri) && IsForbiddenPublicAzureHost(uri.Host))
        {
            throw new DistributedApplicationException(
                $"Azure identity sentinel rejected public Azure host in '{key}' on resource '{resourceName}'.");
        }

        // Also inspect semicolon-delimited connection strings for embedded public endpoints.
        foreach (var segment in rawValue.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = segment.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            var candidate = segment[(separator + 1)..].Trim();
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var embeddedUri) && IsForbiddenPublicAzureHost(embeddedUri.Host))
            {
                throw new DistributedApplicationException(
                    $"Azure identity sentinel rejected public Azure endpoint inside '{key}' on resource '{resourceName}'.");
            }
        }
    }

    private static bool IsAwsOrUnrelatedKey(string key) =>
        key.StartsWith("AWS_", StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("AWS__", StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("LocalStack__", StringComparison.OrdinalIgnoreCase);

    private static bool IsAzureIdentityKey(string key) =>
        WorkloadIdentity.AmbientAzureCredentialKeys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

    private static bool IsAzureEndpointBearingKey(string key) =>
        string.Equals(key, WorkloadIdentity.IdentityEndpointKey, StringComparison.OrdinalIgnoreCase)
        || string.Equals(key, "AZURE_AUTHORITY_HOST", StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("Aspire__Azure__", StringComparison.OrdinalIgnoreCase);
}
