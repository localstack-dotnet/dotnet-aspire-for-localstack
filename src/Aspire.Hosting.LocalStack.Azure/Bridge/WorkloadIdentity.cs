using System.Globalization;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Azure.Floci;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Configures workload environment variables for local Azure authentication without public discovery
/// or developer credential fallback.
/// </summary>
internal static partial class WorkloadIdentity
{
    internal const string TokenCredentialsKey = "AZURE_TOKEN_CREDENTIALS";
    internal const string IdentityEndpointKey = "IDENTITY_ENDPOINT";
    internal const string IdentityHeaderKey = "IDENTITY_HEADER";
    internal const string SslCertFileKey = "SSL_CERT_FILE";

    internal static readonly StringComparison EnvironmentKeyComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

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
        bool isContainer,
        ILogger? logger = null)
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

        // Containers read the read-only bind-mounted CA bundle via SSL_CERT_FILE; log if a user-configured
        // SSL_CERT_FILE is replaced. Supported hosts use Aspire's CertificateAuthorityCollection.
        if (isContainer)
        {
            SetSslCertFileWithOverrideLog(
                context.EnvironmentVariables,
                FlociAzureResource.ContainerScopedCaBundlePath,
                context.Resource?.Name ?? "workload",
                logger);
        }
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

    /// <summary>
    /// Masks Azure identity variables from the host or a container image with empty strings without overwriting any explicit
    /// non-empty model value so the sentinel can still reject explicit model conflicts.
    /// </summary>
    internal static void MaskInheritedAmbientAzureKeys(IDictionary<string, object> environmentVariables)
    {
        ArgumentNullException.ThrowIfNull(environmentVariables);

        foreach (var key in AmbientAzureCredentialKeys.Where(key => !environmentVariables.ContainsKey(key)))
        {
            environmentVariables[key] = string.Empty;
        }
    }

    /// <summary>
    /// Selects <c>EnvironmentCredential</c> on a workload that selects no credential itself. The keys it reads are
    /// masked or rejected, so an unchanged <c>DefaultAzureCredential</c> client fails inside the process. It starts no
    /// developer tool and does not ask the machine's managed identity endpoint for a token.
    /// </summary>
    internal static void SelectUnconfiguredCredential(IDictionary<string, object> environmentVariables)
    {
        ArgumentNullException.ThrowIfNull(environmentVariables);

        var key = environmentVariables.Keys.FirstOrDefault(static candidate =>
            string.Equals(candidate, TokenCredentialsKey, EnvironmentKeyComparison)) ?? TokenCredentialsKey;

        // Azure.Identity reads an empty selector as "not set" and then tries every credential.
        if (!environmentVariables.TryGetValue(key, out var selected)
            || selected is null
            || (selected is string text && string.IsNullOrWhiteSpace(text)))
        {
            environmentVariables[key] = "EnvironmentCredential";
        }
    }

    private static void ClearOrMaskAmbientAzureKeys(IDictionary<string, object> environmentVariables, AzureEndpointView view)
    {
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

    private static void SetSslCertFileWithOverrideLog(
        Dictionary<string, object> environmentVariables,
        string bundlePath,
        string resourceName,
        ILogger? logger)
    {
        if (environmentVariables.ContainsKey(SslCertFileKey) && logger is not null && logger.IsEnabled(LogLevel.Warning))
        {
            LogSslCertFileReplaced(logger, resourceName, SslCertFileKey);
        }

        environmentVariables[SslCertFileKey] = bundlePath;
    }

    [LoggerMessage(Level = LogLevel.Warning, SkipEnabledCheck = true,
        Message = "Floci Azure workload '{ResourceName}' replaces the existing {Variable} setting with the caller-scoped Floci CA bundle.")]
    private static partial void LogSslCertFileReplaced(ILogger logger, string resourceName, string variable);
}
