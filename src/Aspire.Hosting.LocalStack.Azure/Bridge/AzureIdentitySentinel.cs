using System.Globalization;
using System.Net;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Azure.Floci;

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
        ".core.windows.net",
        ".storage.azure.net",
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
        "BrokerCredential",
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

        var hasShadowingTokenCredentials = false;
        foreach (var (key, value) in environmentVariables)
        {
            if (IsAwsOrUnrelatedKey(key))
            {
                continue;
            }

            if (string.Equals(key, WorkloadIdentity.TokenCredentialsKey, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(key, WorkloadIdentity.TokenCredentialsKey, WorkloadIdentity.EnvironmentKeyComparison))
                {
                    hasShadowingTokenCredentials = true;
                }

                if (value is not (null or string))
                {
                    throw new DistributedApplicationException(
                        $"Azure identity sentinel cannot check the credential selection in '{key}' on resource '{resourceName}'. Set it to a plain string.");
                }

                if (value is string selectorText && !string.IsNullOrWhiteSpace(selectorText))
                {
                    ValidateTokenCredentialsSelector(resourceName, key, selectorText);
                    ValidateManagedIdentityIsLocal(resourceName, key, selectorText, environmentVariables);
                }

                continue;
            }

            if (IsAzureIdentityKey(key))
            {
                if (value is null || (value is string identityText && string.IsNullOrWhiteSpace(identityText)))
                {
                    continue;
                }

                var scope = isContainer ? "container" : "host resource";
                throw new DistributedApplicationException(
                    $"Azure identity sentinel rejected foreign Azure credential setting '{key}' on {scope} '{resourceName}'.");
            }

            if (IsAzureEndpointBearingKey(key) && ReadKnownText(value) is { } text)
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

        if (IPAddress.TryParse(host, out var address) && address.GetAddressBytes() is [169, 254, ..])
        {
            // An Azure machine gives out its real identity at a link-local address.
            return true;
        }

        if (ForbiddenPublicAzureHosts.Any(forbidden => string.Equals(host, forbidden, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return ForbiddenPublicAzureSuffixes.Any(suffix => host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Reads a setting as far as its text is known now. It never waits for a deployment, an endpoint, or user input:
    /// an unknown setting returns <see langword="null"/>, and an unknown part of an expression becomes "0", which is
    /// valid both in a host name and as a port.
    /// </summary>
    private static string? ReadKnownText(object? value) => value switch
    {
        null => null,
        string text => text,
        ParameterResource parameter => parameter.TryGetCurrentValue(out var current) ? current : null,
        FlociContainerEndpointValueProvider translated => ReadKnownText(translated.Inner),
        ConnectionStringReference reference => ReadKnownText(reference.ConnectionStringExpression),
        IResourceWithConnectionString resource => ReadKnownText(resource.ConnectionStringExpression),
        IResourceBuilder<IResource> builder => ReadKnownText(builder.Resource),
        ReferenceExpression { IsConditional: true } => null,
        ReferenceExpression expression => string.Format(
            CultureInfo.InvariantCulture,
            expression.Format,
            [.. expression.ValueProviders.Select(static provider => ReadKnownText(provider) ?? "0")]),
        IValueProvider => null,
        // Aspire passes any other value, such as a Uri, to the workload with ToString().
        _ => value.ToString(),
    };

    private static void ValidateTokenCredentialsSelector(string resourceName, string key, string value)
    {
        // Azure.Identity trims the value too.
        if (ForbiddenFallbackCredentials.Any(forbidden => string.Equals(value.Trim(), forbidden, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DistributedApplicationException(
                $"Azure identity sentinel rejected developer-fallback credential selection in '{key}' on resource '{resourceName}'.");
        }
    }

    private static void ValidateManagedIdentityIsLocal(
        string resourceName,
        string key,
        string selector,
        IReadOnlyDictionary<string, object> environmentVariables)
    {
        // With only one of the two settings the client still asks the machine's metadata address for a real token.
        if (string.Equals(selector.Trim(), "ManagedIdentityCredential", StringComparison.OrdinalIgnoreCase)
            && !(HasValue(environmentVariables, WorkloadIdentity.IdentityEndpointKey)
                && HasValue(environmentVariables, WorkloadIdentity.IdentityHeaderKey)))
        {
            throw new DistributedApplicationException(
                $"Azure identity sentinel rejected ManagedIdentityCredential in '{key}' on resource '{resourceName}' because " +
                $"{WorkloadIdentity.IdentityEndpointKey} and {WorkloadIdentity.IdentityHeaderKey} are not both set. " +
                "The client would use the managed identity of the machine.");
        }
    }

    private static bool HasValue(IReadOnlyDictionary<string, object> environmentVariables, string key) =>
        environmentVariables.Any(variable =>
            string.Equals(variable.Key, key, WorkloadIdentity.EnvironmentKeyComparison)
            && variable.Value is not null
            && !(variable.Value is string text && string.IsNullOrWhiteSpace(text)));

    private static void ValidateNoPublicAzureDestination(string resourceName, string key, string rawValue)
    {
        // A setting is one address or a connection string whose parts hold addresses. The clients accept quoted values.
        var candidates = rawValue
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static part => part[(part.IndexOf('=', StringComparison.Ordinal) + 1)..].Trim(' ', '"', '\''))
            .Prepend(rawValue.Trim());
        if (candidates.Any(IsPublicAzureAddress) || IsStorageAccountWithoutEndpoint(rawValue))
        {
            throw new DistributedApplicationException(
                $"Azure identity sentinel rejected public Azure address in '{key}' on resource '{resourceName}'.");
        }
    }

    private static bool IsPublicAzureAddress(string candidate)
    {
        if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
        {
            return IsForbiddenPublicAzureHost(uri.Host);
        }

        // Without a scheme the text is a host name or, as in EndpointSuffix, only the end of one.
        return IsForbiddenPublicAzureHost($"account.{candidate.Split(':')[0]}");
    }

    /// <summary>The Storage client sends an account without any endpoint setting to public Azure.</summary>
    private static bool IsStorageAccountWithoutEndpoint(string text) =>
        text.Contains("AccountName=", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("Endpoint=", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("EndpointSuffix=", StringComparison.OrdinalIgnoreCase);

    private static bool IsAwsOrUnrelatedKey(string key) =>
        key.StartsWith("AWS_", StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("AWS__", StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("LocalStack__", StringComparison.OrdinalIgnoreCase);

    private static bool IsAzureIdentityKey(string key) =>
        WorkloadIdentity.AmbientAzureCredentialKeys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

    private static bool IsAzureEndpointBearingKey(string key) =>
        string.Equals(key, WorkloadIdentity.IdentityEndpointKey, StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("Aspire__Azure__", StringComparison.OrdinalIgnoreCase);
}
