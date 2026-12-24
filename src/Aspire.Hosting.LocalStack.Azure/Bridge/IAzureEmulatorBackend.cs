using Aspire.Hosting.ApplicationModel;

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

    /// <summary>Gives the emulator's address for a public name of a service other than Storage, or null when the emulator does not serve that name.</summary>
    public Uri? TranslateServiceAddress(Uri advertised, string? resourceName) => null;

    /// <summary>Asks the emulator for a token of its managed identity, over the transport of <see cref="CreateLocalArmTransportHandler"/>.</summary>
    public HttpRequestMessage CreateTokenRequest(string audience);
}
