using System.Net.Http.Headers;
using System.Text.Json;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Probes an adopted Azure Storage child resource with a token of the emulator and only at the emulator's own address.
/// Never invokes <c>DefaultAzureCredential</c> or falls back to developer credentials.
/// </summary>
internal sealed class AdoptedStorageChildHealthCheck(IAzureEmulatorBackend emulator, IResource childResource) : IHealthCheck
{
    internal const string StorageApiVersion = "2023-11-03";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (AzureWorkloadAutoWire.FindDeployment(childResource, emulator)?.ProvisioningTaskCompletionSource?.Task is not { IsCompletedSuccessfully: true })
        {
            return HealthCheckResult.Unhealthy($"Adopted Azure resource for '{childResource.Name}' is not provisioned on '{emulator.Name}' yet.");
        }

        var connectionString = await ResolveConnectionStringAsync(childResource, cancellationToken).ConfigureAwait(false);
        var local = emulator.GetLocalArmEndpoint();
        if (!TryExtractServiceUri(connectionString, out var serviceUri)
            || serviceUri.Port != local.Port
            || !serviceUri.Host.EndsWith(local.Host, StringComparison.Ordinal))
        {
            return HealthCheckResult.Unhealthy($"Adopted Azure resource '{childResource.Name}' has no address on '{emulator.Name}'.");
        }

        try
        {
            await emulator.EnsureArmReadyAsync(cancellationToken).ConfigureAwait(false);
            using var client = new HttpClient(emulator.CreateLocalArmTransportHandler()) { Timeout = TimeSpan.FromSeconds(5) };
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"{serviceUri.AbsoluteUri.TrimEnd('/')}?comp=list&maxresults=1"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AcquireTokenAsync(emulator, client, cancellationToken).ConfigureAwait(false));
            request.Headers.Add("x-ms-version", StorageApiVersion);

            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy($"'{childResource.Name}' answers on '{emulator.Name}'.")
                : HealthCheckResult.Unhealthy($"'{childResource.Name}' on '{emulator.Name}' returned HTTP {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            return HealthCheckResult.Unhealthy($"The probe of '{childResource.Name}' on '{emulator.Name}' failed ({ex.GetType().Name}).");
        }
    }

    internal static async Task<string> AcquireTokenAsync(IAzureEmulatorBackend emulator, HttpClient client, CancellationToken cancellationToken)
    {
        using var request = emulator.CreateTokenRequest("https://storage.azure.com/");
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        return doc.RootElement.GetProperty("access_token").GetString() is { Length: > 0 } token
            ? token
            : throw new InvalidOperationException("The emulator returned an empty access token.");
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
}
