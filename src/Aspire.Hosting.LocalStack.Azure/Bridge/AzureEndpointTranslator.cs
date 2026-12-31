using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Validates ARM-advertised Azure service URIs and translates them to verified local emulator destinations
/// before any DNS lookup or network connection occurs.
/// </summary>
internal static class AzureEndpointTranslator
{
    private static readonly (string Suffix, string Path)[] FlociStorage =
    [
        (".blob.core.windows.net", string.Empty),
        (".queue.core.windows.net", "-queue"),
        (".table.core.windows.net", "-table"),
        (".dfs.core.windows.net", string.Empty),
    ];

    private static readonly string[] LocalStackStorageSuffixes =
    [
        ".blob.core.azure.localhost.localstack.cloud",
        ".queue.core.azure.localhost.localstack.cloud",
        ".table.core.azure.localhost.localstack.cloud",
        ".dfs.core.azure.localhost.localstack.cloud",
    ];

    /// <summary>Floci gives out the public names of Azure and serves them under a path. A service gets its line here together with a container test that uses it.</summary>
    private static readonly (string Suffix, string Path)[] FlociServices = [(".search.windows.net", "-search")];

    internal static Uri TranslateForFloci(string advertisedEndpoint, string expectedAccountName, int allocatedHostPort)
    {
        var uri = ParseAndValidateBaseUri(advertisedEndpoint, "Floci Azure");
        var (account, suffix) = ParseStorageAuthority(uri.Host, FlociStorage.Select(static service => service.Suffix), expectedAccountName, "Floci Azure");
        ValidateEmptyOrRootPath(uri, "Floci Azure");

        var path = Array.Find(FlociStorage, service => service.Suffix == suffix).Path;
        return new Uri(string.Create(CultureInfo.InvariantCulture, $"https://127.0.0.1:{allocatedHostPort}/{account}{path}"));
    }

    internal static Uri TranslateForLocalStack(string advertisedEndpoint, string expectedAccountName, int expectedPort)
    {
        var uri = ParseAndValidateBaseUri(advertisedEndpoint, "LocalStack Azure");

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new AzureDeploymentRejectedException(
                $"LocalStack Azure rejected non-HTTPS endpoint '{advertisedEndpoint}' for storage account '{expectedAccountName}'.");
        }

        ParseStorageAuthority(uri.Host, LocalStackStorageSuffixes, expectedAccountName, "LocalStack Azure");
        ValidateEmptyOrRootPath(uri, "LocalStack Azure");

        if (uri.Port != expectedPort)
        {
            throw new AzureDeploymentRejectedException(
                string.Create(CultureInfo.InvariantCulture, $"LocalStack Azure advertised port {uri.Port} for '{expectedAccountName}', which does not match expected local port {expectedPort}."));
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
        var resolved = redirectLocation.IsAbsoluteUri ? redirectLocation : new Uri(currentUri, redirectLocation);

        if (HasUserInfoQueryOrFragment(resolved))
        {
            throw new AzureDeploymentRejectedException(
                $"{backendName} rejected unsafe redirect containing userinfo, query, or fragment on '{resolved.GetLeftPart(UriPartial.Path)}'.");
        }

        if (string.Equals(currentUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(resolved.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new AzureDeploymentRejectedException(
                $"{backendName} rejected unsafe redirect scheme downgrade from '{currentUri.Scheme}' to '{resolved.Scheme}'.");
        }

        if (!string.Equals(currentUri.Host, resolved.Host, StringComparison.OrdinalIgnoreCase) || currentUri.Port != resolved.Port)
        {
            throw new AzureDeploymentRejectedException(
                $"{backendName} rejected redirect to different authority '{resolved.Authority}' (expected '{currentUri.Authority}').");
        }
    }

    internal static bool TryParseHttpAddress(string value, [NotNullWhen(true)] out Uri? address) =>
        Uri.TryCreate(value, UriKind.Absolute, out address)
        && (string.Equals(address.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));

    /// <summary>None of these belongs into the address of an emulator, and each can carry a secret or lead elsewhere.</summary>
    internal static bool HasUserInfoQueryOrFragment(Uri uri) =>
        !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment);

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
        if (!TryParseHttpAddress(value, out var uri))
        {
            throw new AzureDeploymentRejectedException($"{backendName} rejected invalid Azure service URI '{value}'.");
        }

        if (HasUserInfoQueryOrFragment(uri))
        {
            throw new AzureDeploymentRejectedException(
                $"{backendName} rejected Azure service URI '{uri.GetLeftPart(UriPartial.Path)}' containing userinfo, query, or fragment.");
        }

        return uri;
    }

    private static StorageHost ParseStorageAuthority(
        string host,
        IEnumerable<string> suffixes,
        string expectedAccountName,
        string backendName)
    {
        if (suffixes.FirstOrDefault(suffix => host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) is not { } matched)
        {
            throw new AzureDeploymentRejectedException(
                $"{backendName} rejected unrecognized or public Azure host '{host}' for account '{expectedAccountName}'.");
        }

        var account = host[..^matched.Length];

        // Reject lookalike or nested subdomains: account must be a single valid storage label.
        if (!IsValidStorageAccountName(account))
        {
            throw new AzureDeploymentRejectedException(
                $"{backendName} rejected lookalike or invalid storage authority host '{host}'.");
        }

        if (!string.Equals(account, expectedAccountName, StringComparison.OrdinalIgnoreCase))
        {
            throw new AzureDeploymentRejectedException(
                $"{backendName} rejected storage authority '{host}' because it targets account '{account}' instead of expected '{expectedAccountName}'.");
        }

        return new StorageHost(account.ToLowerInvariant(), matched);
    }

    private static void ValidateEmptyOrRootPath(Uri uri, string backendName)
    {
        if (uri.AbsolutePath is not ("/" or ""))
        {
            throw new AzureDeploymentRejectedException(
                $"{backendName} rejected unexpected path '{uri.AbsolutePath}' on advertised storage endpoint '{uri.Host}'.");
        }
    }

    private sealed record StorageHost(string Account, string Suffix);
}
