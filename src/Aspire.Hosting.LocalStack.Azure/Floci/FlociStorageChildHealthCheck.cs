using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Azure.Floci;

/// <summary>
/// Probes an adopted Azure Storage child resource on Floci Azure using only the adopted account's
/// translated local endpoint, Floci's per-run Managed Identity token endpoint, and Floci's caller-scoped CA.
/// Never invokes <c>DefaultAzureCredential</c> or falls back to developer credentials.
/// </summary>
internal sealed class FlociStorageChildHealthCheck(FlociAzureResource floci, IResource childResource) : IHealthCheck
{
    private const string StorageApiVersion = "2023-11-03";
    private const string StorageTokenScope = "https://storage.azure.com/";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!floci.PrimaryEndpoint.IsAllocated)
        {
            return HealthCheckResult.Unhealthy($"Floci Azure emulator '{floci.Name}' endpoint is not allocated.");
        }

        var parentBicep = FindAdoptedParentBicep(childResource);
        if (parentBicep?.ProvisioningTaskCompletionSource?.Task is not { IsCompletedSuccessfully: true })
        {
            return HealthCheckResult.Unhealthy($"Adopted Azure resource for '{childResource.Name}' is not provisioned yet.");
        }

        var connectionString = await ResolveConnectionStringAsync(childResource, cancellationToken).ConfigureAwait(false);
        if (!TryExtractServiceUri(connectionString, out var serviceUri))
        {
            return HealthCheckResult.Unhealthy($"Adopted Azure resource '{childResource.Name}' does not have a valid local endpoint URI.");
        }

        var port = floci.PrimaryEndpoint.Port;
        if (!string.Equals(serviceUri.Host, "127.0.0.1", StringComparison.Ordinal) || serviceUri.Port != port)
        {
            return HealthCheckResult.Unhealthy($"Adopted Azure resource '{childResource.Name}' endpoint does not target local Floci Azure.");
        }

        var caPem = floci.CachedCaCertificatePem;
        if (string.IsNullOrWhiteSpace(caPem))
        {
            try
            {
                await floci.EnsureCaBundleWrittenAsync(cancellationToken).ConfigureAwait(false);
                caPem = floci.CachedCaCertificatePem;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException)
            {
                return HealthCheckResult.Unhealthy($"Floci Azure '{floci.Name}' CA endpoint is unavailable.");
            }
        }

        if (string.IsNullOrWhiteSpace(caPem))
        {
            return HealthCheckResult.Unhealthy($"Floci Azure '{floci.Name}' CA certificate is not available.");
        }

        try
        {
            using var handler = FlociAzureCaTrust.CreateScopedTlsHandler(caPem);
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };

            var token = await AcquireLocalMsiTokenAsync(client, port, cancellationToken).ConfigureAwait(false);
            var probeUri = new Uri(string.Create(CultureInfo.InvariantCulture, $"{serviceUri.AbsoluteUri.TrimEnd('/')}?comp=list&maxresults=1"));
            using var request = new HttpRequestMessage(HttpMethod.Get, probeUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("x-ms-version", StorageApiVersion);

            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return HealthCheckResult.Healthy($"Floci Azure storage child '{childResource.Name}' is reachable via local MSI.");
            }

            return HealthCheckResult.Unhealthy(
                $"Floci Azure storage child '{childResource.Name}' health probe returned HTTP {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            return HealthCheckResult.Unhealthy($"Floci Azure storage child '{childResource.Name}' health probe failed ({ex.GetType().Name}).");
        }
    }

    private async Task<string> AcquireLocalMsiTokenAsync(HttpClient client, int port, CancellationToken cancellationToken)
    {
        var tokenUri = new Uri(string.Create(
            CultureInfo.InvariantCulture,
            $"https://127.0.0.1:{port}/msi/token?api-version=2019-08-01&resource={Uri.EscapeDataString(StorageTokenScope)}"));
        using var request = new HttpRequestMessage(HttpMethod.Get, tokenUri);
        request.Headers.Add("X-IDENTITY-HEADER", floci.ManagedIdentityHeaderSecret);

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var token = doc.RootElement.GetProperty("access_token").GetString();
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("Floci Azure MSI endpoint returned an empty access token.");
        }

        return token;
    }

    private static async Task<string?> ResolveConnectionStringAsync(IResource resource, CancellationToken cancellationToken)
    {
        if (resource is IResourceWithConnectionString withConnectionString)
        {
            return await withConnectionString.ConnectionStringExpression.GetValueAsync(cancellationToken).ConfigureAwait(false);
        }

        if (resource is IResourceWithParent { Parent: IResourceWithConnectionString parentWithConnectionString })
        {
            return await parentWithConnectionString.ConnectionStringExpression.GetValueAsync(cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    internal static bool TryExtractServiceUri(string? connectionString, out Uri serviceUri)
    {
        serviceUri = null!;
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return false;
        }

        if (Uri.TryCreate(connectionString, UriKind.Absolute, out var directUri)
            && string.Equals(directUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            serviceUri = directUri;
            return true;
        }

        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            const string prefix = "Endpoint=";
            if (part.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(part[prefix.Length..], UriKind.Absolute, out var endpointUri)
                && string.Equals(endpointUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                serviceUri = endpointUri;
                return true;
            }
        }

        return false;
    }

    private static AzureBicepResource? FindAdoptedParentBicep(IResource resource)
    {
        var visited = new HashSet<IResource>(ReferenceEqualityComparer.Instance);
        var current = resource is IResourceWithParent withParent ? withParent.Parent : null;
        while (current is not null && visited.Add(current))
        {
            if (current is AzureBicepResource bicep)
            {
                return bicep;
            }

            current = current is IResourceWithParent parent ? parent.Parent : null;
        }

        return null;
    }
}
