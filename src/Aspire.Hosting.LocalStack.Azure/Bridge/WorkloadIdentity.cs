using System.Globalization;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Azure.Floci;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Configures workload environment variables for local Azure authentication without public discovery
/// or developer credential fallback.
/// </summary>
internal static class WorkloadIdentity
{
    internal const string TokenCredentialsKey = "AZURE_TOKEN_CREDENTIALS";
    internal const string IdentityEndpointKey = "IDENTITY_ENDPOINT";
    internal const string IdentityHeaderKey = "IDENTITY_HEADER";
    internal const string SslCertFileKey = "SSL_CERT_FILE";

    internal static readonly string[] AmbientAzureCredentialKeys =
    [
        "AZURE_CLIENT_ID",
        "AZURE_CLIENT_SECRET",
        "AZURE_TENANT_ID",
        "AZURE_AUTHORITY_HOST",
        "AZURE_FEDERATED_TOKEN_FILE",
        "AZURE_CLIENT_CERTIFICATE_PATH",
        "AZURE_CLIENT_CERTIFICATE_PASSWORD",
        "AZURE_USERNAME",
        "AZURE_PASSWORD",
    ];

    internal static void ApplyFlociManagedIdentity(
        EnvironmentCallbackContext context,
        FlociAzureResource emulator,
        bool isContainer)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(emulator);

        if (context.ExecutionContext.IsPublishMode)
        {
            return;
        }

        var view = isContainer ? AzureEndpointView.Container : AzureEndpointView.Host;
        ClearOrMaskAmbientAzureKeys(context.EnvironmentVariables, view);

        var endpointExpression = isContainer
            ? ReferenceExpression.Create(
                $"https://{emulator.Name}:{emulator.PrimaryEndpoint.Property(EndpointProperty.TargetPort)}{FlociAzureConfigurationKeys.ManagedIdentityTokenPath}")
            : ReferenceExpression.Create(
                $"https://127.0.0.1:{emulator.PrimaryEndpoint.Property(EndpointProperty.Port)}{FlociAzureConfigurationKeys.ManagedIdentityTokenPath}");

        context.EnvironmentVariables[TokenCredentialsKey] = "ManagedIdentityCredential";
        context.EnvironmentVariables[IdentityEndpointKey] = endpointExpression;
        context.EnvironmentVariables[IdentityHeaderKey] = emulator.ManagedIdentityHeaderSecret;
        context.EnvironmentVariables[SslCertFileKey] = isContainer
            ? FlociAzureResource.ContainerScopedCaBundlePath
            : emulator.HostScopedCaBundlePath;
    }

    internal static void ApplyFlociManagedIdentity(
        IDictionary<string, object> environmentVariables,
        FlociAzureResource emulator,
        AzureEndpointView view,
        int allocatedHostPort,
        int containerPort,
        string? scopedCaBundlePath)
    {
        ArgumentNullException.ThrowIfNull(environmentVariables);
        ArgumentNullException.ThrowIfNull(emulator);

        var peerHost = view == AzureEndpointView.Host ? "127.0.0.1" : emulator.Name;
        var peerPort = view == AzureEndpointView.Host ? allocatedHostPort : containerPort;
        if (peerPort is <= 0 or > 65535)
        {
            throw new DistributedApplicationException(
                $"Floci Azure managed identity endpoint requires a valid port, got {peerPort}.");
        }

        ClearOrMaskAmbientAzureKeys(environmentVariables, view);

        environmentVariables[TokenCredentialsKey] = "ManagedIdentityCredential";
        environmentVariables[IdentityEndpointKey] = string.Create(
            CultureInfo.InvariantCulture,
            $"https://{peerHost}:{peerPort}{FlociAzureConfigurationKeys.ManagedIdentityTokenPath}");
        environmentVariables[IdentityHeaderKey] = emulator.ManagedIdentityHeaderSecret;

        if (!string.IsNullOrWhiteSpace(scopedCaBundlePath))
        {
            environmentVariables[SslCertFileKey] = scopedCaBundlePath;
        }
    }

    private static void ClearOrMaskAmbientAzureKeys(IDictionary<string, object> environmentVariables, AzureEndpointView view)
    {
        // Host processes inherit the AppHost environment; mask ambient Azure identity variables with empty
        // strings so competing developer or service-principal settings cannot leak into the child process.
        // Containers inherit nothing, so remove conflicting model keys without injecting empty placeholders.
        foreach (var key in AmbientAzureCredentialKeys)
        {
            if (view == AzureEndpointView.Host)
            {
                environmentVariables[key] = string.Empty;
            }
            else
            {
                environmentVariables.Remove(key);
            }
        }
    }
}
