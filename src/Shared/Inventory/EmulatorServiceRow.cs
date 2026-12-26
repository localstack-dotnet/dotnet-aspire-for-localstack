using System.Globalization;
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
        var taken = others.Select(static other => other.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = ResourceNames.WithSuffix(emulator.Name, $"-{service.Key}");
        var number = 1;

        while (taken.Contains(name))
        {
            number++;
            name = ResourceNames.WithSuffix(emulator.Name, string.Create(CultureInfo.InvariantCulture, $"-{service.Key}-{number}"));
        }

        return new EmulatorServiceRow(name, service, emulator)
        {
            Annotations =
            {
                new ResourceSnapshotAnnotation(new CustomResourceSnapshot { ResourceType = service.Title, IconName = service.Icon, Properties = [], IsHidden = true }),
                ManifestPublishingCallbackAnnotation.Ignore,
            },
        };
    }
}
