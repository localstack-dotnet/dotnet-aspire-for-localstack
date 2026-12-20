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

    internal static AzureResolvedEndpoint TranslateForFloci(
        string advertisedEndpoint,
        string expectedAccountName,
        string emulatorResourceName,
        int allocatedHostPort,
        int containerPort,
        AzureEndpointView view,
        bool useHttps = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(advertisedEndpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedAccountName);
        ArgumentException.ThrowIfNullOrWhiteSpace(emulatorResourceName);

        var uri = ParseAndValidateBaseUri(advertisedEndpoint, "Floci Azure");
        var (account, serviceKind) = ParseStorageAuthority(uri.Host, FlociStorageSuffixes, expectedAccountName, "Floci Azure");
        ValidateEmptyOrRootPath(uri, "Floci Azure");

        var scheme = useHttps ? Uri.UriSchemeHttps : Uri.UriSchemeHttp;
        var peerHost = view == AzureEndpointView.Host ? "127.0.0.1" : emulatorResourceName;
        var peerPort = view == AzureEndpointView.Host ? allocatedHostPort : containerPort;
        if (peerPort is <= 0 or > 65535)
        {
            throw new DistributedApplicationException(
                $"Floci Azure endpoint translation requires a valid allocated port for '{expectedAccountName}', got {peerPort}.");
        }

        var pathSegment = serviceKind switch
        {
            "blob" or "dfs" => account,
            "queue" => $"{account}-queue",
            "table" => $"{account}-table",
            _ => throw new DistributedApplicationException($"Unsupported Azure Storage service kind '{serviceKind}'."),
        };

        var logicalUri = new Uri(string.Create(CultureInfo.InvariantCulture, $"{scheme}://{peerHost}:{peerPort}/{pathSegment}"));
        var hostHeader = string.Create(CultureInfo.InvariantCulture, $"{peerHost}:{peerPort}");
        return new AzureResolvedEndpoint(
            LogicalUri: logicalUri,
            ExpectedHostHeader: hostHeader,
            TlsServerName: peerHost,
            ActualPeerHost: peerHost,
            ActualPeerPort: peerPort,
            AccountName: account,
            ServiceKind: serviceKind,
            RequiresCustomCaTrust: useHttps,
            IsLocallyConfinedWithoutPublicDns: true);
    }

    internal static AzureResolvedEndpoint TranslateForLocalStack(
        string advertisedEndpoint,
        string expectedAccountName,
        string emulatorResourceName,
        int expectedPort,
        AzureEndpointView view,
        bool containerAliasRegistered = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(advertisedEndpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedAccountName);
        ArgumentException.ThrowIfNullOrWhiteSpace(emulatorResourceName);

        var uri = ParseAndValidateBaseUri(advertisedEndpoint, "LocalStack Azure");
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new DistributedApplicationException(
                $"LocalStack Azure rejected non-HTTPS endpoint '{advertisedEndpoint}' for storage account '{expectedAccountName}'.");
        }

        var (account, serviceKind) = ParseStorageAuthority(uri.Host, LocalStackStorageSuffixes, expectedAccountName, "LocalStack Azure");
        ValidateEmptyOrRootPath(uri, "LocalStack Azure");

        if (expectedPort is <= 0 or > 65535 || uri.Port != expectedPort)
        {
            throw new DistributedApplicationException(
                $"LocalStack Azure advertised port {uri.Port} for '{expectedAccountName}', which does not match expected local port {expectedPort}.");
        }

        var peerHost = view == AzureEndpointView.Host ? "127.0.0.1" : emulatorResourceName;
        var hostHeader = string.Create(CultureInfo.InvariantCulture, $"{uri.Host}:{uri.Port}");
        var confinedWithoutPublicDns = view == AzureEndpointView.Container && containerAliasRegistered;

        return new AzureResolvedEndpoint(
            LogicalUri: uri,
            ExpectedHostHeader: hostHeader,
            TlsServerName: uri.Host,
            ActualPeerHost: peerHost,
            ActualPeerPort: uri.Port,
            AccountName: account,
            ServiceKind: serviceKind,
            RequiresCustomCaTrust: false,
            IsLocallyConfinedWithoutPublicDns: confinedWithoutPublicDns);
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

        return name.All(static ch => (ch is >= 'a' and <= 'z') || (ch is >= '0' and <= '9'));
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
