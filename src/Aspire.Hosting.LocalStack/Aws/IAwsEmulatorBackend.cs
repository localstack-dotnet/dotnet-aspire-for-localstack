using System.Collections.Immutable;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws.Inventory;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Aws;

internal interface IAwsEmulatorBackend : IResourceWithEndpoints, IResourceWithWaitSupport, ICloudEmulator
{
    public EndpointReference Edge { get; }

    public AwsEmulatorIdentity Identity { get; }

    /// <summary>Gets the connection style every auto-wired workload gets unless it selects its own; null selects by workload type.</summary>
    public AwsConnectionStyle? ConnectionStyle { get; }

    /// <summary>Reads the answer of <c>/_aws/sqs/messages</c>. Both emulators have this address, each with a form of its own.</summary>
    public ImmutableArray<QueueMessage> ReadMessages(string answer);

    ImmutableArray<EmulatorService> IEmulatorWithInventory.KnownServices => AwsServices.Known;

    string IEmulatorWithInventory.Region => Identity.Region;

    Task<HttpClient> IEmulatorWithInventory.ConnectAsync(IHttpClientFactory clients, CancellationToken cancellationToken) => Task.FromResult(EmulatorRequest.Connect(this, clients));
}
