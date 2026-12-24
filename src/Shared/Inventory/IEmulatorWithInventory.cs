using System.Collections.Immutable;
using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>An emulator that can say what is inside it.</summary>
internal interface IEmulatorWithInventory : IResource
{
    /// <summary>Gets whether the dashboard has a row for each service that holds something.</summary>
    public bool ShowResources { get; }

    /// <summary>Gets the services that have a row in the model, so that the command line and agents see them.</summary>
    public ImmutableArray<EmulatorService> KnownServices { get; }

    /// <summary>Gets the region of a regional service.</summary>
    public string Region { get; }

    /// <summary>Lists what is inside the emulator, in its region.</summary>
    public Task<ImmutableArray<ServiceInventory>> ReadInventoryAsync(IHttpClientFactory clients, CancellationToken cancellationToken);
}
