using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <summary>Auto-wires one kind of AWS resource to the enabled AWS cloud emulator.</summary>
internal interface IAwsAutoWireRule
{
    /// <summary>Registers deferred callbacks only; nothing reads the emulator's endpoint here.</summary>
    /// <returns>False when the rule is not for this resource.</returns>
    public bool TryAutoWire(IResource resource, AwsAutoWireContext context);
}
