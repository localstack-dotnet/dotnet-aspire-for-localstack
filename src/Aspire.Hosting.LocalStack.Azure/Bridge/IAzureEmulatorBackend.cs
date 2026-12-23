using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Internal contract implemented by each Azure cloud emulator backend.
/// </summary>
internal interface IAzureEmulatorBackend : IResource
{
    public bool IsEnabled { get; }

    public string BackendDisplayName { get; }

    public string EnabledConfigurationKey { get; }

    public string DefaultSubscriptionId { get; }

    public string DefaultTenantId { get; }

    public string DefaultLocation { get; }

    public string ArmAudience { get; }

    public void ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent);

    public Uri GetLocalArmEndpoint();

    public Task EnsureArmReadyAsync(CancellationToken cancellationToken);

    public HttpMessageHandler CreateLocalArmTransportHandler();

    /// <summary>Gives the address of the emulator for the storage address that ARM advertised, as the host sees it.</summary>
    public Uri TranslateAdvertisedStorageEndpoint(string advertisedEndpoint, string expectedAccountName);

    public IHealthCheck CreateAdoptedStorageChildHealthCheck(IResource childResource);
}
