using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws.Inventory;

/// <summary>The dashboard's row for one AWS service inside the emulator. Hidden as long as the service holds nothing.</summary>
internal sealed class EmulatorServiceRow(string name, AwsService service, IAwsEmulatorBackend emulator) : Resource(name), IResourceWithParent<IAwsEmulatorBackend>
{
    private const int MaxNameLength = 64;

    internal AwsService Service { get; } = service;

    public IAwsEmulatorBackend Parent { get; } = emulator;

    /// <summary>Aspire limits the length of a name, and the name must not be the one of a resource of the AppHost.</summary>
    internal static EmulatorServiceRow Create(AwsService service, IAwsEmulatorBackend emulator, IEnumerable<IResource> others)
    {
        var suffix = $"-{service.Key}";
        if (others.Any(other => string.Equals(other.Name, emulator.Name + suffix, StringComparison.OrdinalIgnoreCase)))
        {
            suffix += "-resources";
        }

        var start = emulator.Name[..Math.Min(emulator.Name.Length, MaxNameLength - suffix.Length)].TrimEnd('-');
        return new EmulatorServiceRow(start + suffix, service, emulator)
        {
            Annotations =
            {
                new ResourceSnapshotAnnotation(new CustomResourceSnapshot { ResourceType = service.Title, IconName = service.Icon, Properties = [], IsHidden = true }),
                ManifestPublishingCallbackAnnotation.Ignore,
            },
        };
    }
}
