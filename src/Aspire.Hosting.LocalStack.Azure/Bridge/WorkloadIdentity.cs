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
    internal const string SslCertDirKey = "SSL_CERT_DIR";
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
        bool isContainer,
        ILogger? logger = null,
        bool hostCaCollectionAttached = false)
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
        // SSL_CERT_FILE is replaced. Supported hosts use Aspire's CertificateAuthorityCollection; warn once if
        // Aspire's certificate trust gatherer will displace an explicit model SSL_CERT_DIR or SSL_CERT_FILE.
        if (isContainer)
        {
            SetSslCertFileWithOverrideLog(
                context.EnvironmentVariables,
                FlociAzureResource.ContainerScopedCaBundlePath,
                context.Resource?.Name ?? "workload",
                logger);
        }
        else if (hostCaCollectionAttached)
        {
            WarnIfHostCertificateEnvDisplaced(context, logger);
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
    /// Masks inherited host Azure identity variables with empty strings without overwriting any explicit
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

    private static void WarnIfHostCertificateEnvDisplaced(EnvironmentCallbackContext context, ILogger? logger)
    {
        if (logger is null || !logger.IsEnabled(LogLevel.Warning))
        {
            return;
        }

        var scope = context.Resource is not null
                    && context.Resource.TryGetLastAnnotation<CertificateAuthorityCollectionAnnotation>(out var caAnnotation)
            ? caAnnotation.Scope ?? CertificateTrustScope.Append
            : CertificateTrustScope.Append;

        if (scope == CertificateTrustScope.None)
        {
            return;
        }

        var dirDisplaced = context.EnvironmentVariables.ContainsKey(SslCertDirKey);
        var fileDisplaced = scope != CertificateTrustScope.Append && context.EnvironmentVariables.ContainsKey(SslCertFileKey);
        if (!dirDisplaced && !fileDisplaced)
        {
            return;
        }

        var variables = (dirDisplaced, fileDisplaced) switch
        {
            (true, true) => $"{SslCertDirKey} and {SslCertFileKey}",
            (true, false) => SslCertDirKey,
            _ => SslCertFileKey,
        };

        LogHostCertificateEnvDisplaced(logger, context.Resource?.Name ?? "workload", variables, scope.ToString());
    }

    [LoggerMessage(Level = LogLevel.Warning, SkipEnabledCheck = true,
        Message = "Floci Azure workload '{ResourceName}' replaces the existing {Variable} setting with the caller-scoped Floci CA bundle.")]
    private static partial void LogSslCertFileReplaced(ILogger logger, string resourceName, string variable);

    [LoggerMessage(Level = LogLevel.Warning, SkipEnabledCheck = true,
        Message = "Aspire certificate trust (scope '{Scope}') on Floci Azure host workload '{ResourceName}' replaces explicit model {Variables}. Configure additional trust with WithCertificateAuthorityCollection or WithCertificateTrustScope.")]
    private static partial void LogHostCertificateEnvDisplaced(ILogger logger, string resourceName, string variables, string scope);
}
