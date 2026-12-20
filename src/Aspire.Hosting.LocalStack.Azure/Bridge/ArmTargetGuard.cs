using System.Runtime.CompilerServices;
using Aspire.Hosting.Azure;
using Azure.Core.Pipeline;
using Azure.ResourceManager;
using Microsoft.Extensions.DependencyInjection;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Redirects Aspire's internal <c>DefaultArmClientProvider._options</c> to the selected local Azure emulator
/// and verifies fail-closed that the resolved ARM target matches the local emulator before any ARM request leaves the host.
/// </summary>
internal static class ArmTargetGuard
{
    internal const string ArmClientProviderInterfaceName = "Aspire.Hosting.Azure.Provisioning.Internal.IArmClientProvider";
    internal const string DefaultArmClientProviderTypeName = "Aspire.Hosting.Azure.Provisioning.Internal.DefaultArmClientProvider";
    internal const string DefaultArmClientProviderAssemblyQualifiedName =
        DefaultArmClientProviderTypeName + ", Aspire.Hosting.Azure";
    internal const string ArmClientOptionsFieldName = "_options";

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = ArmClientOptionsFieldName)]
    private static extern ref ArmClientOptions GetArmClientOptionsField(
        [UnsafeAccessorType(DefaultArmClientProviderAssemblyQualifiedName)] object provider);

    internal static ArmClientOptions ResolveArmClientOptionsOrThrow(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var azureAssembly = typeof(ITokenCredentialProvider).Assembly;
        var contractType = azureAssembly.GetType(ArmClientProviderInterfaceName, throwOnError: false)
            ?? throw new DistributedApplicationException(
                $"Upstream Aspire seam '{ArmClientProviderInterfaceName}' was not found in '{azureAssembly.GetName().Name}'.");

        var provider = services.GetRequiredService(contractType);
        var providerType = provider.GetType();
        if (!string.Equals(providerType.FullName, DefaultArmClientProviderTypeName, StringComparison.Ordinal))
        {
            throw new DistributedApplicationException(
                $"Unexpected Aspire ARM client provider '{providerType.FullName}'; expected '{DefaultArmClientProviderTypeName}'.");
        }

        return GetArmClientOptionsField(provider)
            ?? throw new DistributedApplicationException(
                $"Upstream Aspire ARM provider field '{DefaultArmClientProviderTypeName}.{ArmClientOptionsFieldName}' was null.");
    }

    internal static void ConfigureAndVerifyLocalTarget(
        IServiceProvider services,
        Uri expectedEndpoint,
        string expectedAudience,
        HttpClient localArmHttpClient,
        string backendDisplayName)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(expectedEndpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedAudience);
        ArgumentNullException.ThrowIfNull(localArmHttpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(backendDisplayName);

        if (!IsAllowedLocalArmUri(expectedEndpoint))
        {
            throw new DistributedApplicationException(
                $"{backendDisplayName} refused non-local or non-HTTPS ARM endpoint '{expectedEndpoint.GetLeftPart(UriPartial.Authority)}'.");
        }

        var options = ResolveArmClientOptionsOrThrow(services);
        options.Environment = new ArmEnvironment(expectedEndpoint, expectedAudience);
        options.Transport = new HttpClientTransport(localArmHttpClient);

        VerifyTargetMatchesSelectedEmulatorOrThrow(options, expectedEndpoint, backendDisplayName);
    }

    internal static void VerifyTargetMatchesSelectedEmulatorOrThrow(
        ArmClientOptions options,
        Uri expectedEndpoint,
        string backendDisplayName)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(expectedEndpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(backendDisplayName);

        if (!IsAllowedLocalArmUri(expectedEndpoint))
        {
            throw new DistributedApplicationException(
                $"{backendDisplayName} expected ARM endpoint '{expectedEndpoint.GetLeftPart(UriPartial.Authority)}' is not a valid local HTTPS endpoint.");
        }

        if (options.Environment is not { } environment)
        {
            throw new DistributedApplicationException(
                $"{backendDisplayName} stopped provisioning because the resolved ARM target was unset (would default to public Azure ARM).");
        }

        var resolvedEndpoint = environment.Endpoint;
        if (!IsAllowedLocalArmUri(resolvedEndpoint)
            || !Uri.Equals(resolvedEndpoint, expectedEndpoint))
        {
            throw new DistributedApplicationException(
                $"{backendDisplayName} stopped provisioning because the resolved ARM target '{resolvedEndpoint.GetLeftPart(UriPartial.Authority)}' does not match the selected local emulator '{expectedEndpoint.GetLeftPart(UriPartial.Authority)}'.");
        }
    }

    internal static bool IsAllowedLocalArmUri(Uri uri) =>
        IsAllowedLocalArmRequestUri(uri) && string.IsNullOrEmpty(uri.Query);

    internal static bool IsAllowedLocalArmRequestUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.IsAbsoluteUri
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || uri.Port is <= 0 or > 65535
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        return string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal)
            || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Host, "azure.localhost.localstack.cloud", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".localhost.localstack.cloud", StringComparison.OrdinalIgnoreCase);
    }
}
