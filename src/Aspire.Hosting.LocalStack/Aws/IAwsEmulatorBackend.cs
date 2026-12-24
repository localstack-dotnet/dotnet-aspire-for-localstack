using System.Collections.Immutable;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws.Inventory;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Aws;

internal interface IAwsEmulatorBackend : IResourceWithEndpoints, IResourceWithWaitSupport, IEmulatorWithInventory
{
    public bool IsEnabled { get; }

    public EndpointReference Edge { get; }

    public AwsEmulatorIdentity Identity { get; }

    /// <summary>Gets the connection style every auto-wired workload gets unless it selects its own; null selects by workload type.</summary>
    public AwsConnectionStyle? ConnectionStyle { get; }

    /// <summary>Gets whether the dashboard has a row for each service that holds something.</summary>
    public bool ShowResources { get; }

    public string BackendDisplayName { get; }

    /// <summary>Gets the enablement configuration key for diagnostics only.</summary>
    public string EnabledConfigurationKey { get; }

    /// <summary>Lists what is inside the emulator, in its region.</summary>
    public Task<ImmutableArray<ServiceInventory>> ReadInventoryAsync(HttpClient client, CancellationToken cancellationToken);

    /// <summary>Reads the answer of <c>/_aws/sqs/messages</c>. Both emulators have this address, each with a form of its own.</summary>
    public ImmutableArray<QueueMessage> ReadMessages(string answer);

    public void ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent);

    ImmutableArray<EmulatorService> IEmulatorWithInventory.KnownServices => AwsServices.Known;

    string IEmulatorWithInventory.Region => Identity.Region;

    async Task<ImmutableArray<ServiceInventory>> IEmulatorWithInventory.ReadInventoryAsync(IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        using var client = EmulatorRequest.Connect(this, clients);
        return await ReadInventoryAsync(client, cancellationToken).ConfigureAwait(false);
    }
}
