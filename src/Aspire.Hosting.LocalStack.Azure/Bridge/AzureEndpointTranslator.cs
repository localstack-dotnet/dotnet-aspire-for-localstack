using System.Globalization;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Validates ARM-advertised Azure service URIs and translates them to verified local emulator destinations
/// before any DNS lookup or network connection occurs.
/// </summary>
internal static class AzureEndpointTranslator
{
    private static readonly (string Suffix, string ServiceKind)[] FlociStorageSuffixes =
    [
        (".blob.core.windows.net", "blob"),
        (".queue.core.windows.net", "queue"),
        (".table.core.windows.net", "table"),
        (".dfs.core.windows.net", "dfs"),
    ];

    private static readonly (string Suffix, string ServiceKind)[] LocalStackStorageSuffixes =
    [
        (".blob.core.azure.localhost.localstack.cloud", "blob"),
        (".queue.core.azure.localhost.localstack.cloud", "queue"),
        (".table.core.azure.localhost.localstack.cloud", "table"),
        (".dfs.core.azure.localhost.localstack.cloud", "dfs"),
    ];

    /// <summary>Floci gives out the public names of Azure and serves them under a path. A service gets its line here together with a container test that uses it.</summary>
    private static readonly (string Suffix, string Path)[] FlociServices = [(".search.windows.net", "-search")];

    internal static Uri TranslateForFloci(string advertisedEndpoint, string expectedAccountName, int allocatedHostPort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(advertisedEndpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedAccountName);

        var uri = ParseAndValidateBaseUri(advertisedEndpoint, "Floci Azure");
        var (account, serviceKind) = ParseStorageAuthority(uri.Host, FlociStorageSuffixes, expectedAccountName, "Floci Azure");
        ValidateEmptyOrRootPath(uri, "Floci Azure");

        if (allocatedHostPort is <= 0 or > 65535)
        {
            throw new DistributedApplicationException(
                $"Floci Azure endpoint translation requires a valid allocated port for '{expectedAccountName}', got {allocatedHostPort}.");
        }

        var pathSegment = serviceKind switch
        {
            "blob" or "dfs" => account,
            "queue" => $"{account}-queue",
            "table" => $"{account}-table",
            _ => throw new DistributedApplicationException($"Unsupported Azure Storage service kind '{serviceKind}'."),
        };

        return new Uri(string.Create(CultureInfo.InvariantCulture, $"https://127.0.0.1:{allocatedHostPort}/{pathSegment}"));
    }

    internal static Uri TranslateForLocalStack(string advertisedEndpoint, string expectedAccountName, int expectedPort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(advertisedEndpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedAccountName);

        var uri = ParseAndValidateBaseUri(advertisedEndpoint, "LocalStack Azure");
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new DistributedApplicationException(
                $"LocalStack Azure rejected non-HTTPS endpoint '{advertisedEndpoint}' for storage account '{expectedAccountName}'.");
        }

        ParseStorageAuthority(uri.Host, LocalStackStorageSuffixes, expectedAccountName, "LocalStack Azure");
        ValidateEmptyOrRootPath(uri, "LocalStack Azure");

        if (expectedPort is <= 0 or > 65535 || uri.Port != expectedPort)
        {
            throw new DistributedApplicationException(
                $"LocalStack Azure advertised port {uri.Port} for '{expectedAccountName}', which does not match expected local port {expectedPort}.");
        }

        return uri;
    }

    internal static Uri? TranslateFlociService(Uri advertised, string? resourceName, int allocatedHostPort)
    {
        var service = Array.Find(FlociServices, service => string.Equals(advertised.AbsoluteUri, $"https://{resourceName}{service.Suffix}/", StringComparison.OrdinalIgnoreCase));
        return service.Path is null
            ? null
            : new Uri(string.Create(CultureInfo.InvariantCulture, $"https://127.0.0.1:{allocatedHostPort}/{resourceName}{service.Path}"));
    }

    internal static void ValidateRedirectTarget(Uri currentUri, Uri redirectLocation, string backendName)
    {
        ArgumentNullException.ThrowIfNull(currentUri);
        ArgumentNullException.ThrowIfNull(redirectLocation);

        var resolved = redirectLocation.IsAbsoluteUri ? redirectLocation : new Uri(currentUri, redirectLocation);
        if (!string.IsNullOrEmpty(resolved.UserInfo) || !string.IsNullOrEmpty(resolved.Query) || !string.IsNullOrEmpty(resolved.Fragment))
        {
            throw new DistributedApplicationException(
                $"{backendName} rejected unsafe redirect containing userinfo, query, or fragment on '{resolved.GetLeftPart(UriPartial.Path)}'.");
        }

        if (string.Equals(currentUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(resolved.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new DistributedApplicationException(
                $"{backendName} rejected unsafe redirect scheme downgrade from '{currentUri.Scheme}' to '{resolved.Scheme}'.");
        }

        if (!string.Equals(currentUri.Host, resolved.Host, StringComparison.OrdinalIgnoreCase) || currentUri.Port != resolved.Port)
        {
            throw new DistributedApplicationException(
                $"{backendName} rejected redirect to different authority '{resolved.Host}:{resolved.Port}' (expected '{currentUri.Host}:{currentUri.Port}').");
        }
    }

    internal static bool IsValidStorageAccountName(string name)
    {
        if (name.Length is < 3 or > 24)
        {
            return false;
        }

        return name.All(static ch => ch is (>= 'a' and <= 'z') or (>= '0' and <= '9'));
    }

    private static Uri ParseAndValidateBaseUri(string value, string backendName)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DistributedApplicationException($"{backendName} rejected invalid Azure service URI '{value}'.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new DistributedApplicationException(
                $"{backendName} rejected Azure service URI '{uri.GetLeftPart(UriPartial.Path)}' containing userinfo, query, or fragment.");
        }

        return uri;
    }

    private static (string Account, string ServiceKind) ParseStorageAuthority(
        string host,
        (string Suffix, string ServiceKind)[] suffixes,
        string expectedAccountName,
        string backendName)
    {
        foreach (var (suffix, serviceKind) in suffixes)
        {
            if (!host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var account = host[..^suffix.Length];
            // Reject lookalike or nested subdomains: account must be a single valid storage label.
            if (!IsValidStorageAccountName(account))
            {
                throw new DistributedApplicationException(
                    $"{backendName} rejected lookalike or invalid storage authority host '{host}'.");
            }

            if (!string.Equals(account, expectedAccountName, StringComparison.OrdinalIgnoreCase))
            {
                throw new DistributedApplicationException(
                    $"{backendName} rejected storage authority '{host}' because it targets account '{account}' instead of expected '{expectedAccountName}'.");
            }

            return (account.ToLowerInvariant(), serviceKind);
        }

        throw new DistributedApplicationException(
            $"{backendName} rejected unrecognized or public Azure host '{host}' for account '{expectedAccountName}'.");
    }

    private static void ValidateEmptyOrRootPath(Uri uri, string backendName)
    {
        if (uri.AbsolutePath is not ("/" or ""))
        {
            throw new DistributedApplicationException(
                $"{backendName} rejected unexpected path '{uri.AbsolutePath}' on advertised storage endpoint '{uri.Host}'.");
        }
    }
}
