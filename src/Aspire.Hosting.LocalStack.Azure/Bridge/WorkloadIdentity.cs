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

        ClearOrMaskAmbientAzureKeys(context.EnvironmentVariables, isContainer);

        var endpointExpression = isContainer
            ? ReferenceExpression.Create(
                $"https://{emulator.ContainerHostName}:{emulator.PrimaryEndpoint.Property(EndpointProperty.TargetPort)}{FlociAzureConfigurationKeys.ManagedIdentityTokenPath}")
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

    /// <summary>
    /// Masks Azure identity variables from the host or a container image with empty strings without overwriting any explicit
    /// non-empty model value so the sentinel can still reject explicit model conflicts.
    /// </summary>
    internal static void MaskInheritedAmbientAzureKeys(IDictionary<string, object> environmentVariables, bool isContainer)
    {
        ArgumentNullException.ThrowIfNull(environmentVariables);

        // Nobody can see what an image carries. A program inherits only what is there, and any other name has to stay absent: an empty value
        // would hide one from a .env file, and Go's azidentity refuses an empty AZURE_CLIENT_ID.
        foreach (var key in AmbientAzureCredentialKeys.Where(key =>
            !environmentVariables.ContainsKey(key) && (isContainer || Environment.GetEnvironmentVariable(key) is not null)))
        {
            environmentVariables[key] = string.Empty;
        }
    }

    /// <summary>
    /// Selects <c>EnvironmentCredential</c> on a workload that selects no credential itself. The keys it reads are
    /// masked or rejected, so an unchanged <c>DefaultAzureCredential</c> client fails inside the process. It starts no
    /// developer tool and does not ask the machine's managed identity endpoint for a token.
    /// </summary>
    /// <returns>Whether the workload had selected none.</returns>
    internal static bool SelectUnconfiguredCredential(IDictionary<string, object> environmentVariables, string credential = "EnvironmentCredential")
    {
        ArgumentNullException.ThrowIfNull(environmentVariables);

        var key = environmentVariables.Keys.FirstOrDefault(static candidate =>
            string.Equals(candidate, TokenCredentialsKey, EnvironmentKeyComparison)) ?? TokenCredentialsKey;

        // Azure.Identity reads an empty selector as "not set" and then tries every credential.
        if (!environmentVariables.TryGetValue(key, out var selected)
            || selected is null
            || (selected is string text && string.IsNullOrWhiteSpace(text)))
        {
            environmentVariables[key] = credential;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Lets an app sign in to LocalStack Azure, unless it selects a credential itself. The values follow Azure App Service: the client sends
    /// the header, and the emulator does not check it.
    /// </summary>
    internal static void SelectLocalStackManagedIdentity(IDictionary<string, object> environmentVariables, LocalStackAzureResource emulator, bool isContainer)
    {
        if (SelectUnconfiguredCredential(environmentVariables, "ManagedIdentityCredential"))
        {
            environmentVariables[IdentityEndpointKey] = emulator.IdentityEndpoint;
            environmentVariables[IdentityHeaderKey] = "local";
            if (isContainer)
            {
                // The empty value hides one from the image. LocalStack takes any ID, and Go's azidentity refuses an empty one.
                environmentVariables.Remove("AZURE_CLIENT_ID");
            }
        }
    }

    /// <summary>Hides the Azure identity that the program would inherit. What the AppHost sets on the program stays.</summary>
    /// <returns>Whether the login is off. It is not when the AppHost selects a credential for the program.</returns>
    internal static bool TakeLogin(IDictionary<string, object> environmentVariables)
    {
        MaskInheritedAmbientAzureKeys(environmentVariables, isContainer: false);
        return SelectUnconfiguredCredential(environmentVariables);
    }

    private static void ClearOrMaskAmbientAzureKeys(Dictionary<string, object> environmentVariables, bool isContainer)
    {
        foreach (var key in AmbientAzureCredentialKeys)
        {
            // Only a program on the machine inherits a name, and only an empty value hides that. Where nothing is inherited, the name has to
            // be absent: Go's azidentity refuses an empty AZURE_CLIENT_ID.
            if (isContainer || Environment.GetEnvironmentVariable(key) is null)
            {
                environmentVariables.Remove(key);
            }
            else
            {
                environmentVariables[key] = string.Empty;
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
