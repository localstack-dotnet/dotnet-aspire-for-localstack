using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>The dashboard's row for one service inside the emulator. Hidden as long as the service holds nothing.</summary>
internal sealed class EmulatorServiceRow(string name, EmulatorService service, IEmulatorWithInventory emulator) : Resource(name), IResourceWithParent<IEmulatorWithInventory>
{
    internal EmulatorService Service { get; } = service;

    public IEmulatorWithInventory Parent { get; } = emulator;

    /// <summary>The name must not be the one of a resource of the AppHost.</summary>
    internal static EmulatorServiceRow Create(EmulatorService service, IEmulatorWithInventory emulator, IEnumerable<IResource> others)
    {
        var suffix = $"-{service.Key}";
        if (others.Any(other => string.Equals(other.Name, emulator.Name + suffix, StringComparison.OrdinalIgnoreCase)))
        {
            suffix += "-resources";
        }

        return new EmulatorServiceRow(ResourceNames.WithSuffix(emulator.Name, suffix), service, emulator)
        {
            Annotations =
            {
                new ResourceSnapshotAnnotation(new CustomResourceSnapshot { ResourceType = service.Title, IconName = service.Icon, Properties = [], IsHidden = true }),
                ManifestPublishingCallbackAnnotation.Ignore,
            },
        };
    }
}
