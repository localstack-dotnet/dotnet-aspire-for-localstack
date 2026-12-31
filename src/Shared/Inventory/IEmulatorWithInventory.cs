using System.Collections.Immutable;
using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>An emulator that can say what is inside it.</summary>
internal interface IEmulatorWithInventory : IResource
{
    /// <summary>Gets the services that have a row in the model, so that the command line and agents see them.</summary>
    public ImmutableArray<EmulatorService> KnownServices { get; }

    /// <summary>Gets the region that the lists are limited to, if there is one.</summary>
    public string? Region { get; }

    /// <summary>Gives a client that reaches only the emulator, for the lists and for the commands.</summary>
    public Task<HttpClient> ConnectAsync(IHttpClientFactory clients, CancellationToken cancellationToken);

    /// <summary>Lists what is inside the emulator, in its region.</summary>
    public Task<ImmutableArray<ServiceInventory>> ReadInventoryAsync(HttpClient client, CancellationToken cancellationToken);
}
