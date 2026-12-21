using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <summary>Auto-wires one kind of AWS resource to the enabled AWS cloud emulator.</summary>
internal interface IAwsAutoWireRule
{
    public bool Applies(IResource resource);

    public bool Applies(IResource resource, IReadOnlyCollection<IResource> modelResources) => Applies(resource);

    /// <summary>Registers deferred callbacks only; nothing reads the emulator's endpoint here.</summary>
    public void AutoWire(IResource resource, AwsAutoWireContext context);
}
